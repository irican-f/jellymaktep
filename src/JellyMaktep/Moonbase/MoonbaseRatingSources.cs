// Moved from JellyBot (PlexBot/Jobs/MoonbaseRatingSourcesJob): same behaviour, now inside Jellyfin.
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Jellyfin.Data.Events.Users;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Security;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace JellyMaktep.Moonbase;

/// <summary>
/// Makes sure every user's Moonbase (Moonfin) settings list MyAnimeList among the MDBList rating sources.
/// Moonbase 3.1.1 only finds the server's MDBList key through a user's stored settings, so a user without
/// settings gets no ratings at all. A user who already has MyAnimeList is skipped: a choice made in an app is kept.
/// Talks to Moonbase over HTTP on the local server, never through its files.
/// </summary>
public sealed class MoonbaseRatingSources(
    IHttpClientFactory httpClientFactory,
    IServerApplicationHost host,
    IAuthenticationManager auth,
    ILogger<MoonbaseRatingSources> logger)
{
    public const string ApiKeyName = "JellyMaktep";
    private const string MyAnimeList = "myanimelist";

    private static readonly string[] RatingSources =
        ["imdb", "tomatoes", "popcorn", "metacritic", "letterboxd", "tmdb", "trakt", "rogerebert", MyAnimeList];

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Writes the sources for the users who need them. Stops quietly when Moonbase can't be used.</summary>
    public async Task<int> RunAsync(IReadOnlyList<Guid> userIds, IProgress<double>? progress, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var http = await ClientAsync().ConfigureAwait(false);
            var written = 0;
            for (var i = 0; i < userIds.Count; i++)
            {
                var url = $"Moonfin/Settings/{userIds[i]:N}";
                using var response = await http.GetAsync(url, ct).ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                switch (Classify(response.StatusCode, body))
                {
                    case Answer.SyncOff:
                        logger.LogWarning("Moonbase settings sync is off, rating sources not written this run");
                        return written;
                    case Answer.NotInstalled:
                        logger.LogWarning("Moonbase is not installed, rating sources not written this run");
                        return written;
                    case Answer.Settings when !NeedsWriting(ReadRatingSources(string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body))):
                        break;
                    default:
                        using (var post = await http.PostAsJsonAsync(url, new
                        {
                            settings = new { global = new { mdblistRatingSources = RatingSources } },
                            mergeMode = "merge",
                        }, ct).ConfigureAwait(false))
                        {
                            post.EnsureSuccessStatusCode();
                        }

                        written++;
                        logger.LogInformation("Moonbase rating sources written for user {UserId}", userIds[i]);
                        break;
                }

                progress?.Report(100.0 * (i + 1) / userIds.Count);
            }

            logger.LogInformation("Moonbase rating sources: {Count} user(s) written", written);
            return written;
        }
        finally
        {
            _gate.Release();
        }
    }

    public enum Answer
    {
        Settings,
        NoSettings,
        NotInstalled,
        SyncOff,
    }

    /// <summary>
    /// Moonbase answers 404 "No settings found for user" for a user who never saved settings; a bare 404 means
    /// the route is missing (plugin not installed); 503 means Settings Sync is off.
    /// </summary>
    public static Answer Classify(HttpStatusCode status, string body) => status switch
    {
        HttpStatusCode.ServiceUnavailable => Answer.SyncOff,
        HttpStatusCode.NotFound when body.Contains("No settings found", StringComparison.OrdinalIgnoreCase) => Answer.NoSettings,
        HttpStatusCode.NotFound => Answer.NotInstalled,
        _ when (int)status >= 400 => throw new HttpRequestException($"Moonbase answered {(int)status}", null, status),
        _ => Answer.Settings,
    };

    public static IReadOnlyCollection<string>? ReadRatingSources(JsonNode? settings) =>
        settings?["global"]?["mdblistRatingSources"] is JsonArray sources
            ? sources.Select(s => s?.ToString() ?? string.Empty).ToList()
            : null;

    public static bool NeedsWriting(IReadOnlyCollection<string>? ratingSources) =>
        ratingSources is null || !ratingSources.Contains(MyAnimeList, StringComparer.OrdinalIgnoreCase);

    /// <summary>A client on the local server, authenticated with the plugin's own API key (created once, found by name after).</summary>
    private async Task<HttpClient> ClientAsync()
    {
        var key = (await auth.GetApiKeys().ConfigureAwait(false)).FirstOrDefault(k => k.AppName == ApiKeyName)?.AccessToken;
        if (key == null)
        {
            await auth.CreateApiKey(ApiKeyName).ConfigureAwait(false);
            key = (await auth.GetApiKeys().ConfigureAwait(false)).First(k => k.AppName == ApiKeyName).AccessToken;
        }

        var http = httpClientFactory.CreateClient();
        http.BaseAddress = new Uri(host.GetApiUrlForLocalAccess().TrimEnd('/') + "/");
        http.Timeout = TimeSpan.FromSeconds(30);
        http.DefaultRequestHeaders.Add("Authorization", $"MediaBrowser Token=\"{key}\"");
        return http;
    }
}

/// <summary>Dashboard → Scheduled tasks → JellyMaktep → Moonbase rating sources. Every hour by default.</summary>
public sealed class MoonbaseRatingSourcesTask(MoonbaseRatingSources sources, IUserManager users) : IScheduledTask
{
    public string Name => "Moonbase rating sources";

    public string Key => "JellyMaktepMoonbaseRatingSources";

    public string Description => "Adds MyAnimeList to every user's Moonbase MDBList rating sources (users without Moonbase settings get no ratings otherwise).";

    public string Category => "JellyMaktep";

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken) =>
        sources.RunAsync(users.GetUsersIds().ToList(), progress, cancellationToken);

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
        [new TaskTriggerInfo { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = TimeSpan.FromHours(1).Ticks }];
}

/// <summary>A new user gets their rating sources right away instead of at the next hourly run.</summary>
public sealed class MoonbaseNewUser(MoonbaseRatingSources sources, ILogger<MoonbaseNewUser> logger) : IEventConsumer<UserCreatedEventArgs>
{
    public Task OnEvent(UserCreatedEventArgs eventArgs)
    {
        var userId = eventArgs.Argument.Id;

        // Off the creating request, so a slow or failing Moonbase never delays or fails the user creation.
        _ = Task.Run(async () =>
        {
            try
            {
                await sources.RunAsync([userId], null, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Moonbase rating sources for new user {UserId} failed", userId);
            }
        });
        return Task.CompletedTask;
    }
}

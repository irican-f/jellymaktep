using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Jellyfin.Database.Implementations.Entities;
using JellyMaktep.JellyBot;
using JellyMaktep.Notifications;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace JellyMaktep.Tests;

public sealed class JellyBotTests : IDisposable
{
    private static readonly Guid Alice = Guid.NewGuid();

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jellymaktep-tests-" + Guid.NewGuid().ToString("N"));

    private readonly User _alice = new("alice", "provider", "reset") { Id = Alice };
    private readonly List<(List<Guid> Users, LiveSignal Signal)> _signals = [];
    private readonly List<NotificationCenter> _centers = [];

    private string FilePath => Path.Combine(_folder, "jellybot.json");

    public void Dispose()
    {
        _centers.ForEach(center => center.Dispose());
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Tokens_left_out_are_kept_and_empty_ones_are_cleared()
    {
        var store = new JellyBotStore(FilePath);
        Assert.Null(store.Save(new() { Url = " https://bot.example/ ", AccessTokenId = "made-up-id", AccessToken = "made-up-token" }));
        Assert.Null(store.Save(new() { Url = "https://bot.example/new" }));

        var saved = new JellyBotStore(FilePath).Load();
        Assert.Equal(("https://bot.example/new", "made-up-id", "made-up-token"), (saved.Url, saved.AccessTokenId, saved.AccessToken));

        Assert.Null(store.Save(new() { Url = "https://bot.example", AccessTokenId = "", AccessToken = "" }));
        saved = store.Load();
        Assert.Equal(("https://bot.example", null, null), (saved.Url, saved.AccessTokenId, saved.AccessToken));
    }

    [Fact]
    public void Clearing_the_address_clears_the_tokens_with_it()
    {
        var store = new JellyBotStore(FilePath);
        store.Save(new() { Url = "https://bot.example", AccessTokenId = "made-up-id", AccessToken = "made-up-token" });
        Assert.Null(store.Save(new() { Url = "" }));
        Assert.Equal((null, null, null), (store.Load().Url, store.Load().AccessTokenId, store.Load().AccessToken));
        Assert.DoesNotContain("made-up", File.ReadAllText(FilePath));
    }

    [Theory]
    [InlineData("bot.example", null, null)]
    [InlineData("ftp://bot.example", null, null)]
    [InlineData("https://me:secret@bot.example", null, null)]
    [InlineData("https://bot.example?x=1", null, null)]
    [InlineData("http://bot.example", "made-up-id", "made-up-token")]
    [InlineData("https://bot.example", "made-up-id", null)]
    [InlineData("https://bot.example", null, "made-up-token")]
    [InlineData("https://bot.example", "made-up-id", "made up\ntoken")]
    public void What_can_not_work_is_refused_without_repeating_it(string url, string? id, string? token)
    {
        var store = new JellyBotStore(FilePath);
        var refusal = store.Save(new() { Url = url, AccessTokenId = id, AccessToken = token });
        Assert.NotNull(refusal);
        Assert.DoesNotContain("made", refusal);
        Assert.DoesNotContain("secret", refusal);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Tokens_never_go_over_plain_http_the_kept_ones_neither()
    {
        var store = new JellyBotStore(FilePath);
        Assert.Null(store.Save(new() { Url = "http://192.168.1.2:5000" }));
        store.Save(new() { Url = "https://bot.example", AccessTokenId = "made-up-id", AccessToken = "made-up-token" });

        Assert.Contains("https://", store.Save(new() { Url = "http://bot.example" }));
        Assert.Equal("https://bot.example", store.Load().Url);
        Assert.Null(store.Save(new() { Url = "http://bot.example", AccessTokenId = "", AccessToken = "" }));
    }

    [Fact]
    public void A_signed_in_user_gets_the_address_and_the_tokens_never_cached()
    {
        var controller = Controller(Alice);
        Assert.Equal("""{"Configured":false}""", Json(controller.Get().Value));

        new JellyBotStore(FilePath).Save(new() { Url = "https://bot.example", AccessTokenId = "made-up-id", AccessToken = "made-up-token" });
        Assert.Equal(
            """{"Configured":true,"Url":"https://bot.example","AccessTokenId":"made-up-id","AccessToken":"made-up-token"}""",
            Json(controller.Get().Value));
        Assert.Equal("no-store", controller.Response.Headers.CacheControl);
    }

    [Fact]
    public void Nobody_gets_nothing()
    {
        new JellyBotStore(FilePath).Save(new() { Url = "https://bot.example", AccessTokenId = "made-up-id", AccessToken = "made-up-token" });
        // An API key passes [Authorize] without being a user.
        foreach (var controller in new[] { Controller(null), Controller(Guid.NewGuid()) })
        {
            var answer = controller.Get();
            Assert.IsType<UnauthorizedResult>(answer.Result);
            Assert.Null(answer.Value);
        }

        Assert.NotNull(typeof(JellyBotController).GetCustomAttribute<AuthorizeAttribute>());
        Assert.DoesNotContain(typeof(JellyBotController).GetMethods(), m => m.GetCustomAttribute<AllowAnonymousAttribute>() != null);
    }

    [Fact]
    public void The_dashboard_only_learns_whether_a_token_is_there()
    {
        new JellyBotStore(FilePath).Save(new() { Url = "https://bot.example", AccessTokenId = "made-up-id", AccessToken = "made-up-token" });
        var controller = Controller(Alice);
        Assert.Equal("""{"Url":"https://bot.example","HasTokens":true}""", Json(controller.GetSettings().Value));
        Assert.Equal("no-store", controller.Response.Headers.CacheControl);

        foreach (var name in new[] { nameof(JellyBotController.GetSettings), nameof(JellyBotController.PutSettings) })
        {
            Assert.Equal("RequiresElevation", typeof(JellyBotController).GetMethod(name)!.GetCustomAttribute<AuthorizeAttribute>()?.Policy);
        }
    }

    [Fact]
    public void Saving_tells_every_open_app_without_saying_what()
    {
        Assert.IsType<NoContentResult>(Controller(Alice).PutSettings(
            new() { Url = "https://bot.example", AccessTokenId = "made-up-id", AccessToken = "made-up-token" }));
        var (users, signal) = Assert.Single(_signals);
        Assert.Equal([Alice], users);
        Assert.Equal("JellyMaktepJellyBot", signal.Name);
        Assert.Empty(signal.Arguments);

        Assert.IsType<BadRequestObjectResult>(Controller(Alice).PutSettings(new() { Url = "not an address" }));
        Assert.Single(_signals);
    }

    // As Jellyfin serializes: PascalCase, no nulls.
    private static string Json(object? value) => JsonSerializer.Serialize(
        value, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });

    private JellyBotController Controller(Guid? userId)
    {
        var claims = userId is { } id ? new[] { new Claim("Jellyfin-UserId", id.ToString("N")) } : [];
        var users = Fake<IUserManager>.Create((method, args) => method switch
        {
            nameof(IUserManager.GetUserById) when (Guid)args[0]! == Alice => _alice,
            nameof(IUserManager.GetUsers) => new[] { _alice },
            _ => null,
        });
        var sessions = Fake<ISessionManager>.Create((method, args) =>
        {
            _signals.Add(((List<Guid>)args[0]!, (LiveSignal)args[2]!));
            return Task.CompletedTask;
        });
        var center = new NotificationCenter(new NotificationStore(_folder), sessions, users, NullLogger<NotificationCenter>.Instance);
        _centers.Add(center);
        return new JellyBotController(new JellyBotStore(FilePath), users, center)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims)) } },
        };
    }

    /// <summary>One of Jellyfin's large interfaces, answered by a function.</summary>
    public class Fake<T> : DispatchProxy
        where T : class
    {
        private Func<string, object?[], object?> _answer = (_, _) => null;

        public static T Create(Func<string, object?[], object?> answer)
        {
            var fake = Create<T, Fake<T>>();
            ((Fake<T>)(object)fake)._answer = answer;
            return fake;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => _answer(method!.Name, args ?? []);
    }
}

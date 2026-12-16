// Ported from Moonbase (Moonfin-Client/Plugin, Jellyfin/backend/Services/NewMediaNotifier.cs), GPL-3.0.
// Adapted for JellyMaktep: structured notifications, Jellyfin 12 user types instead of reflection,
// no per-library or "only shows I watch" options.
using System.Collections.Concurrent;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace JellyMaktep.Notifications;

/// <summary>
/// Notifies opted-in users when a movie or episodes land in the library. Additions are grouped per
/// movie / series and flushed after a quiet period, so a season drop gives one notification. Each
/// user only hears about what they can see; more than a few titles at once give one summary.
/// </summary>
public sealed class NewMediaNotifier : IHostedService, IDisposable
{
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan MaxPending = TimeSpan.FromMinutes(5);

    // Boot triggers library scans whose additions are not new to anyone.
    private static readonly TimeSpan StartupSuppression = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FlushScanInterval = TimeSpan.FromSeconds(15);
    private const int MaxGroupsPerFlush = 5;

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly NotificationStore _store;
    private readonly NotificationCenter _center;
    private readonly ILogger<NewMediaNotifier> _logger;
    private readonly ConcurrentDictionary<Guid, PendingGroup> _pending = new();
    private Timer? _flushTimer;
    private DateTime _startedAt;

    public NewMediaNotifier(ILibraryManager libraryManager, IUserManager userManager, NotificationStore store, NotificationCenter center, ILogger<NewMediaNotifier> logger)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _store = store;
        _center = center;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _startedAt = DateTime.UtcNow;
        _libraryManager.ItemAdded += OnItemAdded;
        _flushTimer = new Timer(_ => Flush(), null, FlushScanInterval, FlushScanInterval);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemAdded;
        _flushTimer?.Dispose();
        _flushTimer = null;
        return Task.CompletedTask;
    }

    public void Dispose() => _flushTimer?.Dispose();

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        try
        {
            var now = DateTime.UtcNow;
            if (now - _startedAt < StartupSuppression || e.Item is not { IsVirtualItem: false } item)
            {
                return;
            }

            switch (item)
            {
                case Movie movie:
                    _pending.TryAdd(movie.Id, new PendingGroup(movie, null, now));
                    break;

                // A new episode's SeriesId can still be empty here, so the series comes from its folders.
                case Episode { Series: { } series } episode:
                    _pending.AddOrUpdate(series.Id, _ => new PendingGroup(series, episode, now), (_, g) => g.Add(episode, now));
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "newMedia: event handling failed");
        }
    }

    private void Flush()
    {
        try
        {
            var now = DateTime.UtcNow;
            var due = _pending
                .Where(p => now - p.Value.LastSeen >= QuietPeriod || now - p.Value.FirstSeen >= MaxPending)
                .Select(p => _pending.TryRemove(p.Key, out var g) ? g : null)
                .OfType<PendingGroup>()
                .ToList();
            if (due.Count == 0)
            {
                return;
            }

            var recipients = _store.UsersWithNewMedia();
            _logger.LogInformation("newMedia: {Groups} titles ready for {Users} opted-in users", due.Count, recipients.Count);
            foreach (var userId in recipients)
            {
                if (_userManager.GetUserById(userId) is not { } user)
                {
                    continue;
                }

                // IsVisibleStandalone also checks library access, not only ratings and tags.
                var wanted = due.Where(g => g.Title.IsVisibleStandalone(user)).ToList();
                if (wanted.Count > MaxGroupsPerFlush)
                {
                    _center.Send(userId, new Notification { Type = NotificationTypes.LibraryNew, Kind = "Summary", Count = wanted.Sum(g => g.Count) });
                    continue;
                }

                foreach (var group in wanted)
                {
                    _center.Send(userId, group.ToNotification());
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "newMedia: flush failed");
        }
    }

    /// <summary>A movie, or the new episodes of one series.</summary>
    private sealed class PendingGroup
    {
        private readonly List<Episode> _episodes = new();

        public PendingGroup(BaseItem title, Episode? episode, DateTime now)
        {
            Title = title;
            FirstSeen = now;
            LastSeen = now;
            if (episode != null)
            {
                _episodes.Add(episode);
            }
        }

        public BaseItem Title { get; }

        public DateTime FirstSeen { get; }

        public DateTime LastSeen { get; private set; }

        public int Count => Math.Max(1, _episodes.Count);

        public PendingGroup Add(Episode episode, DateTime now)
        {
            lock (_episodes)
            {
                _episodes.Add(episode);
            }

            LastSeen = now;
            return this;
        }

        public Notification ToNotification()
        {
            if (Title is not Series)
            {
                return new Notification { Type = NotificationTypes.LibraryNew, Kind = "Movie", ItemId = Title.Id, Name = Title.Name };
            }

            var seasons = _episodes.Select(e => e.ParentIndexNumber ?? e.Season?.IndexNumber).Distinct().ToList();
            var season = seasons.Count == 1 ? seasons[0] : null;
            var numbers = season == null ? null : _episodes.Select(e => e.IndexNumber).OfType<int>().Distinct().Order().ToList();
            return new Notification
            {
                Type = NotificationTypes.LibraryNew,
                Kind = "NewEpisodes",
                ItemId = Title.Id,
                SeriesId = Title.Id,
                Name = Title.Name,
                SeasonNumber = season,
                EpisodeNumbers = numbers is { Count: > 0 } ? numbers : null,
                Count = Count,
            };
        }
    }
}

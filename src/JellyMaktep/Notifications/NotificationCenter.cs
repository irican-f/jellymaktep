// Ported from Moonbase (Moonfin-Client/Plugin, Jellyfin/backend/Services/NotificationCenter.cs), GPL-3.0.
// Adapted for JellyMaktep: no push, no quiet hours; the live channel is Jellyfin's own websocket.
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging;

namespace JellyMaktep.Notifications;

/// <summary>
/// The one way every source notifies a user: stores the notification (with the per-title replace
/// rule) and tells the user's open sessions over Jellyfin's websocket so the app refreshes its feed.
/// Also signals a server message's audience when the message becomes active.
/// </summary>
public sealed class NotificationCenter : IDisposable
{
    /// <summary>The GeneralCommand name of the live signal.</summary>
    public const string SignalName = "JellyMaktepNotifications";

    /// <summary>The GeneralCommand name that tells the app to ask for JellyBot's settings again.</summary>
    public const string JellyBotSignalName = "JellyMaktepJellyBot";

    private static readonly TimeSpan StartCheckInterval = TimeSpan.FromSeconds(30);

    private readonly NotificationStore _store;
    private readonly ISessionManager _sessions;
    private readonly IUserManager _users;
    private readonly ILogger<NotificationCenter> _logger;
    private readonly Timer _startTimer;
    private DateTime _lastStartCheck = DateTime.UtcNow;

    public NotificationCenter(NotificationStore store, ISessionManager sessions, IUserManager users, ILogger<NotificationCenter> logger)
    {
        _store = store;
        _sessions = sessions;
        _users = users;
        _logger = logger;
        _startTimer = new Timer(_ => SignalStartedMessages(), null, StartCheckInterval, StartCheckInterval);
    }

    public void Dispose() => _startTimer.Dispose();

    /// <summary>Stores the notification for the user and signals their open sessions. False when it was dropped ("ready" already there).</summary>
    public bool Send(Guid userId, Notification notification)
    {
        var stored = _store.Add(userId, notification, DateTime.UtcNow);
        if (stored == null)
        {
            _logger.LogInformation("notify: {Type} for user {UserId} dropped, a ready one is already there", notification.Type, userId);
            return false;
        }

        Signal([userId], "Notification");
        return true;
    }

    /// <summary>Signals the message's audience when it is active now (after a save or a broadcast).</summary>
    public void MessageChanged(ServerMessage message)
    {
        var now = DateTime.UtcNow;
        if ((message.StartUtc == null || message.StartUtc <= now) && (message.EndUtc == null || now < message.EndUtc))
        {
            Signal(AudienceOf(message), "Message");
        }
    }

    /// <summary>Tells every open session that JellyBot's settings changed, without saying what they are.</summary>
    public void JellyBotChanged() => Signal(_users.GetUsers().Select(u => u.Id).ToList(), new LiveSignal(JellyBotSignalName, []));

    private void SignalStartedMessages()
    {
        try
        {
            var now = DateTime.UtcNow;
            var since = _lastStartCheck;
            _lastStartCheck = now;
            foreach (var message in _store.Messages().Where(m => m.StartUtc > since && m.StartUtc <= now))
            {
                MessageChanged(message);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "notify: checking started messages failed");
        }
    }

    private List<Guid> AudienceOf(ServerMessage message) => _users.GetUsers()
        .Where(u => message.IsFor(u.Id, u.HasPermission(PermissionKind.IsAdministrator)))
        .Select(u => u.Id)
        .ToList();

    // A GeneralCommand with our own name: Jellyfin delivers it to every websocket session of the
    // users; clients that don't know the name ignore it. The app then pulls the feed.
    private void Signal(List<Guid> userIds, string reason) =>
        Signal(userIds, new LiveSignal(SignalName, new Dictionary<string, string> { ["Reason"] = reason }));

    private void Signal(List<Guid> userIds, LiveSignal data)
    {
        if (userIds.Count == 0)
        {
            return;
        }

        _ = _sessions.SendMessageToUserSessions(userIds, SessionMessageType.GeneralCommand, data, CancellationToken.None)
            .ContinueWith(t => _logger.LogWarning(t.Exception, "notify: live signal failed"), TaskContinuationOptions.OnlyOnFaulted);
    }
}

/// <summary>The Data of the live signal's GeneralCommand websocket message.</summary>
public sealed record LiveSignal(string Name, Dictionary<string, string> Arguments);

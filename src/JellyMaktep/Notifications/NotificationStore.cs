// Ported from Moonbase (Moonfin-Client/Plugin, Jellyfin/backend/Services/NotificationStore.cs and the
// ServerMessage model of PluginConfiguration.cs), GPL-3.0. Adapted for JellyMaktep: structured
// notifications instead of composed text, per-item read state, server messages stored here.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JellyMaktep.Notifications;

public static class NotificationTypes
{
    public const string JellyBotReady = "jellybot.ready";
    public const string LibraryNew = "library.new";
    public const string Message = "message";
    public const string FriendRequest = "friend.request";
    public const string FriendAccepted = "friend.accepted";
}

/// <summary>One notification for one user. Only structured fields: the app writes the text.</summary>
public sealed class Notification
{
    public string Id { get; set; } = string.Empty;

    public string Type { get; set; } = string.Empty;

    public DateTime Date { get; set; }

    public bool Read { get; set; }

    public Guid? ItemId { get; set; }

    public Guid? SeriesId { get; set; }

    public string? Name { get; set; }

    public string? Kind { get; set; }

    public int? SeasonNumber { get; set; }

    public List<int>? EpisodeNumbers { get; set; }

    public int? Count { get; set; }

    /// <summary>Tomes and chapters that arrived, as labels: "T04", "Ch 1096".</summary>
    public List<string>? BookUnits { get; set; }

    /// <summary>The other user, for friend notifications.</summary>
    public Guid? UserId { get; set; }

    /// <summary>What the notification is about: the series for episodes, else the item, else the other user.</summary>
    [JsonIgnore]
    public Guid? Key => SeriesId ?? ItemId ?? UserId;
}

/// <summary>An admin message (Moonbase's model): shown to its audience between its start and end.</summary>
public sealed class ServerMessage
{
    public const int MaxStored = 50;
    public const int MaxBodyLength = 2000;
    public const int MaxTitleLength = 120;
    public const string DeliveryInbox = "inbox";
    public const string DeliveryPopup = "popup";
    public const string DeliveryBanner = "banner";
    public const string AudienceAll = "all";
    public const string AudienceUsers = "users";
    public const string AudienceAdmins = "admins";
    private static readonly string[] Colors = ["white", "green", "blue", "yellow", "red"];

    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;

    public string Color { get; set; } = "white";

    public string Delivery { get; set; } = DeliveryInbox;

    public string? ActionLabel { get; set; }

    public string? ActionUrl { get; set; }

    /// <summary>A title the button opens in the app; replaces ActionUrl.</summary>
    public Guid? ItemId { get; set; }

    /// <summary>The title's name, filled only in the admin list (never stored).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ItemName { get; set; }

    public DateTime? StartUtc { get; set; }

    public DateTime? EndUtc { get; set; }

    public string Audience { get; set; } = AudienceAll;

    public List<string> TargetUserIds { get; set; } = new();

    public DateTime CreatedUtc { get; set; }

    public string? CreatedByUserId { get; set; }

    /// <summary>When it enters the feed: its creation, or its start when that is later.</summary>
    [JsonIgnore]
    public DateTime FeedDate => StartUtc > CreatedUtc ? StartUtc.Value : CreatedUtc;

    public bool IsVisibleTo(Guid userId, bool isAdmin, DateTime nowUtc) =>
        (StartUtc == null || nowUtc >= StartUtc) && (EndUtc == null || nowUtc < EndUtc) && IsFor(userId, isAdmin);

    public bool IsFor(Guid userId, bool isAdmin) => Audience switch
    {
        AudienceAdmins => isAdmin,
        AudienceUsers => TargetUserIds.Any(id => Guid.TryParse(id, out var target) && target == userId),
        _ => true,
    };

    /// <summary>Cleans admin input: bad values fall back to defaults, a non-http(s) link is dropped.</summary>
    public void Sanitize()
    {
        Title = Truncate(Title?.Trim() ?? string.Empty, MaxTitleLength);
        Body = Truncate(Body?.Trim() ?? string.Empty, MaxBodyLength);
        Color = Colors.Contains(Color) ? Color : "white";
        Delivery = Delivery is DeliveryPopup or DeliveryBanner ? Delivery : DeliveryInbox;
        Audience = Audience is AudienceUsers or AudienceAdmins ? Audience : AudienceAll;
        TargetUserIds = Audience != AudienceUsers
            ? new List<string>()
            : (TargetUserIds ?? new()).Where(id => Guid.TryParse(id, out _)).Select(id => Guid.Parse(id).ToString("N")).Distinct().ToList();
        ActionLabel = string.IsNullOrWhiteSpace(ActionLabel) ? null : Truncate(ActionLabel.Trim(), 40);
        ActionUrl = Uri.TryCreate(ActionUrl?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.ToString() : null;

        ItemName = null;
        ItemId = ItemId == Guid.Empty ? null : ItemId;

        // One button: a title (label optional) wins over a link; a link needs a label and a label needs a link.
        if (ItemId != null)
        {
            ActionUrl = null;
        }
        else if (ActionUrl == null || ActionLabel == null)
        {
            ActionUrl = null;
            ActionLabel = null;
        }

        if (StartUtc.HasValue && EndUtc.HasValue && EndUtc <= StartUtc)
        {
            EndUtc = null;
        }

        StartUtc = StartUtc?.ToUniversalTime();
        EndUtc = EndUtc?.ToUniversalTime();
    }

    /// <summary>Drops ended messages, then the oldest past <see cref="MaxStored"/>.</summary>
    public static void Prune(List<ServerMessage> messages, DateTime nowUtc)
    {
        messages.RemoveAll(m => m.EndUtc < nowUtc);
        foreach (var extra in messages.OrderBy(m => m.CreatedUtc).Take(Math.Max(0, messages.Count - MaxStored)).ToList())
        {
            messages.Remove(extra);
        }
    }

    // Never cuts a surrogate pair in half.
    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..(char.IsHighSurrogate(value[max - 1]) ? max - 1 : max)];
}

/// <summary>A user's notifications, read state of server messages, and preferences.</summary>
public sealed class UserNotifications
{
    public bool NewMedia { get; set; }

    public List<Notification> Items { get; set; } = new();

    public List<string> ReadMessageIds { get; set; } = new();
}

/// <summary>One feed row: a notification, or a server message with its text.</summary>
public sealed record FeedItem(
    string Id,
    string Type,
    DateTime Date,
    bool Read,
    Guid? ItemId = null,
    Guid? SeriesId = null,
    string? Name = null,
    string? Kind = null,
    int? SeasonNumber = null,
    IReadOnlyList<int>? EpisodeNumbers = null,
    int? Count = null,
    string? Title = null,
    string? Body = null,
    string? Color = null,
    string? Delivery = null,
    string? ActionLabel = null,
    string? ActionUrl = null,
    Guid? UserId = null,
    int? Order = null,
    IReadOnlyList<string>? BookUnits = null)
{
    public static FeedItem From(Notification n) =>
        new(n.Id, n.Type, n.Date, n.Read, n.ItemId, n.SeriesId, n.Name, n.Kind, n.SeasonNumber, n.EpisodeNumbers, n.Count, UserId: n.UserId, BookUnits: n.BookUnits);

    /// <param name="order">The message's position in the admin list (0 = top): which popup or banner shows first.</param>
    public static FeedItem From(ServerMessage m, bool read, Guid? itemId, int order) =>
        new(m.Id, NotificationTypes.Message, m.FeedDate, read, itemId, Title: m.Title, Body: m.Body, Color: m.Color,
            Delivery: m.Delivery, ActionLabel: m.ActionLabel, ActionUrl: m.ActionUrl, Order: order);
}

/// <summary>A page of the feed. <see cref="Cursor"/> is the newest entry of the whole feed; <see cref="NextBefore"/> pages older.</summary>
public sealed record FeedPage(IReadOnlyList<FeedItem> Items, int UnreadCount, string? Cursor, string? NextBefore);

/// <summary>
/// Notifications in one JSON file per user, server messages in messages.json, written atomically.
/// </summary>
public sealed class NotificationStore
{
    /// <summary>Moonbase keeps 50 per user.</summary>
    public const int MaxItems = 50;

    /// <summary>Same title within this window replaces instead of adding a row.</summary>
    public static readonly TimeSpan ReplaceWindow = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    // ponytail: one global lock for every file; per-user locks if contention ever shows up.
    private readonly Lock _gate = new();
    private readonly string _folder;

    public NotificationStore(string folder) => _folder = folder;

    public static string CursorOf(DateTime date) => date.Ticks.ToString(CultureInfo.InvariantCulture);

    public static bool TryParseCursor(string? cursor, out long ticks)
    {
        ticks = 0;
        return cursor == null || long.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out ticks);
    }

    /// <summary>
    /// Adds a notification at the top. A notification with the same key (series id for episodes)
    /// within 24 h is replaced; "ready" wins over "new", so a "new" after a "ready" is dropped.
    /// Returns the stored notification, or null when dropped.
    /// </summary>
    public Notification? Add(Guid userId, Notification n, DateTime now)
    {
        lock (_gate)
        {
            var state = Load(userId);
            var previous = n.Key == null
                ? null
                : state.Items.FirstOrDefault(i => i.Key == n.Key && now - i.Date < ReplaceWindow);
            if (previous != null)
            {
                if (previous.Type == NotificationTypes.JellyBotReady && n.Type == NotificationTypes.LibraryNew)
                {
                    return null;
                }

                if (previous.Type == NotificationTypes.LibraryNew && n.Type == NotificationTypes.LibraryNew && n.Kind is "NewEpisodes" or "NewBooks" && previous.Kind == n.Kind)
                {
                    Merge(previous, n);
                }

                state.Items.Remove(previous);
            }

            n.Id = Guid.NewGuid().ToString("N");
            n.Read = false;

            // Strictly increasing per user, so a cursor never skips a notification made in the same tick.
            var newest = state.Items.Count > 0 ? state.Items.Max(i => i.Date) : DateTime.MinValue;
            n.Date = now > newest ? now : newest.AddTicks(1);
            state.Items.Insert(0, n);
            if (state.Items.Count > MaxItems)
            {
                state.Items.RemoveRange(MaxItems, state.Items.Count - MaxItems);
            }

            Save(userId, state);
            return n;
        }
    }

    /// <summary>
    /// The caller's notifications and the server messages visible to them, newest first.
    /// A message's ItemId is kept only when <paramref name="canSee"/> says the caller can see that item.
    /// </summary>
    public FeedPage Feed(Guid userId, bool isAdmin, DateTime now, string? after, string? before, int limit, Func<Guid, bool>? canSee = null)
    {
        if (!TryParseCursor(after, out var afterTicks) || !TryParseCursor(before, out var beforeTicks))
        {
            throw new FormatException("after and before are cursors returned by this endpoint.");
        }

        lock (_gate)
        {
            var state = Load(userId);
            var all = state.Items.Select(FeedItem.From)
                .Concat(LoadMessages().Select((m, order) => (m, order)).Where(x => x.m.IsVisibleTo(userId, isAdmin, now))
                    .Select(x => FeedItem.From(x.m, state.ReadMessageIds.Contains(x.m.Id), x.m.ItemId is { } id && canSee?.Invoke(id) == true ? id : null, x.order)))
                .OrderByDescending(i => i.Date)
                .ToList();
            var matching = all
                .Where(i => (after == null || i.Date.Ticks > afterTicks) && (before == null || i.Date.Ticks < beforeTicks))
                .ToList();
            var page = matching.Take(limit).ToList();
            var cursor = all.Count > 0 ? CursorOf(all[0].Date) : after;
            var nextBefore = matching.Count > page.Count ? CursorOf(page[^1].Date) : null;
            return new FeedPage(page, all.Count(i => !i.Read), cursor, nextBefore);
        }
    }

    /// <summary>Marks the given ids read (notifications or visible messages), or all of them. Returns the unread count.</summary>
    public int MarkRead(Guid userId, bool isAdmin, IReadOnlyCollection<string> ids, bool all, DateTime now)
    {
        lock (_gate)
        {
            var state = Load(userId);
            foreach (var n in state.Items.Where(n => all || ids.Contains(n.Id)))
            {
                n.Read = true;
            }

            var messages = LoadMessages();
            var visible = messages.Where(m => m.IsVisibleTo(userId, isAdmin, now)).ToList();
            var visibleIds = visible.Select(m => m.Id).ToHashSet();
            state.ReadMessageIds = state.ReadMessageIds
                .Concat(visible.Where(m => all || ids.Contains(m.Id)).Select(m => m.Id))
                .Where(id => messages.Any(m => m.Id == id))
                .Distinct()
                .ToList();
            Save(userId, state);
            return state.Items.Count(n => !n.Read) + visibleIds.Count(id => !state.ReadMessageIds.Contains(id));
        }
    }

    /// <summary>Marks read the user's notifications about <paramref name="key"/> (for friends: the other user's id).</summary>
    public void MarkReadByKey(Guid userId, Guid key)
    {
        lock (_gate)
        {
            var state = Load(userId);
            var unread = state.Items.Where(n => n.Key == key && !n.Read).ToList();
            unread.ForEach(n => n.Read = true);
            if (unread.Count > 0)
            {
                Save(userId, state);
            }
        }
    }

    public bool GetNewMedia(Guid userId)
    {
        lock (_gate)
        {
            return Load(userId).NewMedia;
        }
    }

    public void SetNewMedia(Guid userId, bool on)
    {
        lock (_gate)
        {
            var state = Load(userId);
            state.NewMedia = on;
            Save(userId, state);
        }
    }

    /// <summary>Users who turned "new in the library" on (off by default, so only users with a file).</summary>
    public List<Guid> UsersWithNewMedia()
    {
        lock (_gate)
        {
            return !Directory.Exists(_folder)
                ? new List<Guid>()
                : Directory.EnumerateFiles(_folder, "*.json")
                    .Select(p => Guid.TryParse(Path.GetFileNameWithoutExtension(p), out var id) ? id : Guid.Empty)
                    .Where(id => id != Guid.Empty && Load(id).NewMedia)
                    .ToList();
        }
    }

    public List<ServerMessage> Messages()
    {
        lock (_gate)
        {
            return LoadMessages();
        }
    }

    /// <summary>Creates a message, or replaces the one with the same id in place. Returns it, or null when it has no text.</summary>
    public ServerMessage? SaveMessage(ServerMessage message, Guid? callerId, DateTime now)
    {
        message.Sanitize();
        if (message.Title.Length == 0 && message.Body.Length == 0)
        {
            return null;
        }

        lock (_gate)
        {
            var messages = LoadMessages();
            var existing = messages.FindIndex(m => string.Equals(m.Id, message.Id, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                message.Id = messages[existing].Id;
                message.CreatedUtc = messages[existing].CreatedUtc;
                message.CreatedByUserId = messages[existing].CreatedByUserId;
                messages[existing] = message;
            }
            else
            {
                message.Id = Guid.NewGuid().ToString("N");
                message.CreatedUtc = now;
                message.CreatedByUserId = callerId?.ToString("N");
                messages.Insert(0, message);
            }

            ServerMessage.Prune(messages, now);
            SaveMessages(messages);
            return message;
        }
    }

    /// <summary>Puts the given ids first in that order; the others keep their place after them.</summary>
    public void ReorderMessages(IReadOnlyList<string> ids)
    {
        lock (_gate)
        {
            var messages = LoadMessages();
            var ordered = ids.Select(id => messages.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)))
                .OfType<ServerMessage>()
                .Distinct()
                .ToList();
            SaveMessages(ordered.Concat(messages.Except(ordered)).ToList());
        }
    }

    public bool DeleteMessage(string id)
    {
        lock (_gate)
        {
            var messages = LoadMessages();
            var removed = messages.RemoveAll(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
            {
                SaveMessages(messages);
            }

            return removed;
        }
    }

    // Two "new" for the same title: one row counting both.
    private static void Merge(Notification previous, Notification n)
    {
        n.Count = (previous.Count ?? 1) + (n.Count ?? 1);
        n.BookUnits = previous.BookUnits != null && n.BookUnits != null ? previous.BookUnits.Union(n.BookUnits).ToList() : null;
        if (previous.SeasonNumber == n.SeasonNumber && previous.EpisodeNumbers != null && n.EpisodeNumbers != null)
        {
            n.EpisodeNumbers = previous.EpisodeNumbers.Union(n.EpisodeNumbers).Order().ToList();
        }
        else
        {
            n.SeasonNumber = null;
            n.EpisodeNumbers = null;
        }
    }

    private UserNotifications Load(Guid userId) => Read<UserNotifications>(Path.Combine(_folder, userId.ToString("N") + ".json")) ?? new();

    private void Save(Guid userId, UserNotifications state) => Write(Path.Combine(_folder, userId.ToString("N") + ".json"), state);

    private List<ServerMessage> LoadMessages() => Read<List<ServerMessage>>(Path.Combine(_folder, "messages", "messages.json")) ?? new();

    private void SaveMessages(List<ServerMessage> messages) => Write(Path.Combine(_folder, "messages", "messages.json"), messages);

    private static T? Read<T>(string path)
    {
        if (!File.Exists(path))
        {
            return default;
        }

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(stream, Json);
    }

    private static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Json));
        File.Move(temp, path, overwrite: true);
    }
}

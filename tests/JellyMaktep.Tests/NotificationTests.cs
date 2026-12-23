using System.Reflection;
using JellyMaktep.Notifications;
using Microsoft.AspNetCore.Authorization;

namespace JellyMaktep.Tests;

public sealed class NotificationTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jellymaktep-notif-" + Guid.NewGuid().ToString("N"));
    private readonly NotificationStore _store;
    private readonly Guid _alice = Guid.NewGuid();
    private readonly Guid _bob = Guid.NewGuid();

    public NotificationTests() => _store = new NotificationStore(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void A_user_never_sees_another_users_notifications()
    {
        _store.Add(_alice, Ready(Guid.NewGuid()), Now);

        Assert.Single(Feed(_alice).Items);
        Assert.Empty(Feed(_bob).Items);
        Assert.Equal(0, Feed(_bob).UnreadCount);

        // Bob marking Alice's id read changes nothing for Alice.
        _store.MarkRead(_bob, false, [Feed(_alice).Items[0].Id], false, Now);
        Assert.Equal(1, Feed(_alice).UnreadCount);
    }

    [Fact]
    public void Read_state_by_id_and_all_and_it_persists()
    {
        var first = _store.Add(_alice, Ready(Guid.NewGuid()), Now)!;
        _store.Add(_alice, Ready(Guid.NewGuid()), Now.AddMinutes(1));
        Assert.Equal(2, Feed(_alice).UnreadCount);

        Assert.Equal(1, _store.MarkRead(_alice, false, [first.Id], false, Now));
        Assert.True(Feed(_alice).Items.Single(i => i.Id == first.Id).Read);

        Assert.Equal(0, _store.MarkRead(_alice, false, [], true, Now));
        Assert.Equal(0, new NotificationStore(_folder).Feed(_alice, false, Now, null, null, 50).UnreadCount);
    }

    [Fact]
    public void Feed_is_newest_first_with_cursor_and_paging()
    {
        for (var i = 0; i < 5; i++)
        {
            _store.Add(_alice, Ready(Guid.NewGuid()), Now.AddMinutes(i));
        }

        var page = _store.Feed(_alice, false, Now, null, null, 2);
        Assert.Equal(2, page.Items.Count);
        Assert.True(page.Items[0].Date > page.Items[1].Date);
        Assert.Equal(NotificationStore.CursorOf(page.Items[0].Date), page.Cursor);
        Assert.NotNull(page.NextBefore);

        var older = _store.Feed(_alice, false, Now, null, page.NextBefore, 10);
        Assert.Equal(3, older.Items.Count);
        Assert.Null(older.NextBefore);

        // A background check: nothing after the cursor, then one new.
        Assert.Empty(_store.Feed(_alice, false, Now, page.Cursor, null, 50).Items);
        _store.Add(_alice, Ready(Guid.NewGuid()), Now.AddMinutes(10));
        Assert.Single(_store.Feed(_alice, false, Now, page.Cursor, null, 50).Items);

        Assert.Throws<FormatException>(() => _store.Feed(_alice, false, Now, "nope", null, 50));
    }

    [Fact]
    public void Same_tick_notifications_get_distinct_cursors()
    {
        _store.Add(_alice, Ready(Guid.NewGuid()), Now);
        var cursor = Feed(_alice).Cursor;
        _store.Add(_alice, Ready(Guid.NewGuid()), Now);
        Assert.Single(_store.Feed(_alice, false, Now, cursor, null, 50).Items);
    }

    [Fact]
    public void Keeps_the_newest_50()
    {
        for (var i = 0; i < 60; i++)
        {
            _store.Add(_alice, Ready(Guid.NewGuid()), Now.AddMinutes(i));
        }

        Assert.Equal(50, _store.Feed(_alice, false, Now, null, null, 100).Items.Count);
    }

    [Fact]
    public void Same_title_within_24h_replaces_and_ready_wins()
    {
        var series = Guid.NewGuid();

        // "new" then "ready": the ready replaces it, unread again.
        _store.Add(_alice, New(series, 1), Now);
        _store.MarkRead(_alice, false, [], true, Now);
        _store.Add(_alice, Ready(Guid.NewGuid(), series), Now.AddHours(1));
        var only = Assert.Single(Feed(_alice).Items);
        Assert.Equal(NotificationTypes.JellyBotReady, only.Type);
        Assert.False(only.Read);

        // "ready" then "new": the new is dropped.
        Assert.Null(_store.Add(_alice, New(series, 2), Now.AddHours(2)));
        Assert.Equal(NotificationTypes.JellyBotReady, Assert.Single(Feed(_alice).Items).Type);

        // Past 24 h it is a new row.
        _store.Add(_alice, New(series, 3), Now.AddHours(26));
        Assert.Equal(2, Feed(_alice).Items.Count);
    }

    [Fact]
    public void Two_new_for_one_series_merge_their_episodes()
    {
        var series = Guid.NewGuid();
        _store.Add(_alice, New(series, 1, 2), Now);
        _store.Add(_alice, New(series, 3), Now.AddMinutes(5));

        var item = Assert.Single(Feed(_alice).Items);
        Assert.Equal(3, item.Count);
        Assert.Equal([1, 2, 3], item.EpisodeNumbers);
    }

    [Fact]
    public void Book_units_reach_the_feed_and_merge_like_episodes()
    {
        var series = Guid.NewGuid();
        _store.Add(_alice, Books(NotificationTypes.LibraryNew, series, "T04"), Now);
        _store.Add(_alice, Books(NotificationTypes.LibraryNew, series, "T04", "Ch 43.5"), Now.AddMinutes(5));
        Assert.Equal(["T04", "Ch 43.5"], Assert.Single(Feed(_alice).Items).BookUnits);

        // JellyBot's own events replace each other, like its episodes.
        _store.Add(_alice, Books(NotificationTypes.JellyBotReady, series, "T05"), Now.AddMinutes(6));
        Assert.Equal(["T05"], Assert.Single(Feed(_alice).Items).BookUnits);
    }

    [Fact]
    public void Book_units_are_validated()
    {
        static string? Error(params string[] units) =>
            new SendInput { Type = NotificationTypes.JellyBotReady, BookUnits = [.. units] }.Validate();

        Assert.Null(new SendInput { Type = NotificationTypes.JellyBotReady }.Validate());
        Assert.Null(Error("T04", "Ch 1096"));
        Assert.NotNull(Error(""));
        Assert.NotNull(Error(new string('x', 33)));
        Assert.NotNull(Error(Enumerable.Repeat("T01", 501).ToArray()));
    }

    [Fact]
    public void Message_audience_start_and_end()
    {
        var everyone = Save(new ServerMessage { Title = "all" });
        Save(new ServerMessage { Title = "admins", Audience = ServerMessage.AudienceAdmins });
        Save(new ServerMessage { Title = "alice", Audience = ServerMessage.AudienceUsers, TargetUserIds = [_alice.ToString()] });
        Save(new ServerMessage { Title = "later", StartUtc = Now.AddHours(1) });
        Save(new ServerMessage { Title = "ended", StartUtc = Now.AddHours(-2), EndUtc = Now.AddHours(-1) });

        Assert.Equal(["alice", "all"], Titles(_alice, false, Now).Order());
        Assert.Equal(["admins", "all"], Titles(_bob, true, Now).Order());
        Assert.Contains("later", Titles(_bob, false, Now.AddHours(2)));

        // A message's read state is per user.
        _store.MarkRead(_alice, false, [everyone.Id], false, Now);
        Assert.True(Feed(_alice).Items.Single(i => i.Id == everyone.Id).Read);
        Assert.False(Feed(_bob).Items.Single(i => i.Id == everyone.Id).Read);
        Assert.Equal(1, Feed(_alice).UnreadCount);
    }

    [Fact]
    public void A_message_that_starts_later_enters_the_feed_after_the_cursor()
    {
        _store.Add(_alice, Ready(Guid.NewGuid()), Now);
        var cursor = Feed(_alice).Cursor;
        Save(new ServerMessage { Title = "later", StartUtc = Now.AddHours(1) });

        Assert.Single(_store.Feed(_alice, false, Now.AddHours(2), cursor, null, 50).Items, i => i.Type == NotificationTypes.Message);
    }

    [Fact]
    public void Message_input_is_sanitized()
    {
        Assert.Null(_store.SaveMessage(new ServerMessage { Title = "  " }, null, Now));
        var m = Save(new ServerMessage
        {
            Title = new string('t', 200), Color = "pink", Delivery = "shout", Audience = "users", TargetUserIds = ["x", _alice.ToString()],
            ActionLabel = "Go", ActionUrl = "javascript:alert(1)",
        });
        Assert.Equal(ServerMessage.MaxTitleLength, m.Title.Length);
        Assert.Equal(("white", "inbox"), (m.Color, m.Delivery));
        Assert.Equal([_alice.ToString("N")], m.TargetUserIds);
        Assert.Null(m.ActionUrl);
        Assert.Null(m.ActionLabel);
    }

    [Fact]
    public void Banner_delivery_round_trips_and_bad_values_fall_back()
    {
        var banner = Save(new ServerMessage { Title = "b", Delivery = "banner" });
        Assert.Equal("banner", _store.Messages().Single(m => m.Id == banner.Id).Delivery);
        Assert.Equal("banner", Feed(_alice).Items.Single().Delivery);
        Assert.Equal(1, Feed(_alice).UnreadCount);
        Assert.Equal(0, _store.MarkRead(_alice, false, [banner.Id], false, Now));
        Assert.Equal("inbox", Save(new ServerMessage { Title = "x", Delivery = "Banner" }).Delivery);
    }

    [Fact]
    public void An_item_id_drops_the_link_and_keeps_an_optional_label()
    {
        var item = Guid.NewGuid();
        var m = Save(new ServerMessage { Title = "t", ItemId = item, ActionLabel = "Go", ActionUrl = "https://example.com/", ItemName = "stored?" });
        Assert.Equal((item, "Go", (string?)null, (string?)null), (m.ItemId!.Value, m.ActionLabel, m.ActionUrl, m.ItemName));
        Assert.Null(Save(new ServerMessage { Title = "t", ItemId = item }).ActionLabel);
        Assert.Null(Save(new ServerMessage { Title = "t", ItemId = Guid.Empty }).ItemId);
    }

    [Fact]
    public void A_message_item_id_reaches_only_callers_who_can_see_it()
    {
        var item = Guid.NewGuid();
        Save(new ServerMessage { Title = "t", ItemId = item, Delivery = "banner" });
        Assert.Equal(item, _store.Feed(_alice, false, Now, null, null, 50, id => id == item).Items.Single().ItemId);
        Assert.Null(_store.Feed(_bob, false, Now, null, null, 50, _ => false).Items.Single().ItemId);
        Assert.Null(Feed(_bob).Items.Single().ItemId);
    }

    [Fact]
    public void Messages_reorder_and_delete()
    {
        var a = Save(new ServerMessage { Title = "a" });
        var b = Save(new ServerMessage { Title = "b" });
        Assert.Equal(["b", "a"], _store.Messages().Select(m => m.Title));
        _store.ReorderMessages([a.Id]);
        Assert.Equal(["a", "b"], _store.Messages().Select(m => m.Title));
        Assert.True(_store.DeleteMessage(b.Id));
        Assert.False(_store.DeleteMessage(b.Id));
    }

    [Fact]
    public void Feed_messages_carry_their_list_order()
    {
        var a = Save(new ServerMessage { Title = "a" });
        var b = Save(new ServerMessage { Title = "b" });
        _store.ReorderMessages([a.Id]);
        var orders = _store.Feed(_alice, false, Now, null, null, 50).Items.ToDictionary(i => i.Title!, i => i.Order);
        Assert.Equal(0, orders["a"]);
        Assert.Equal(1, orders["b"]);
    }

    [Fact]
    public void New_media_is_off_by_default()
    {
        Assert.False(_store.GetNewMedia(_alice));
        _store.Add(_bob, Ready(Guid.NewGuid()), Now);
        _store.SetNewMedia(_alice, true);
        Assert.Equal([_alice], _store.UsersWithNewMedia());
    }

    [Fact]
    public void Only_send_and_admin_endpoints_require_elevation()
    {
        var elevated = typeof(NotificationsController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<AuthorizeAttribute>().Any(a => a.Policy == "RequiresElevation"))
            .Select(m => m.Name)
            .Order();
        Assert.Equal(["Broadcast", "DeleteMessage", "GetMessages", "ReorderMessages", "SaveMessage", "Send"], elevated);
        Assert.NotNull(typeof(NotificationsController).GetCustomAttribute<AuthorizeAttribute>());

        // Caller endpoints never take a user id.
        foreach (var name in new[] { "GetFeed", "MarkRead", "GetPrefs", "PutPrefs" })
        {
            Assert.DoesNotContain(typeof(NotificationsController).GetMethod(name)!.GetParameters(), p => p.Name == "userId");
        }
    }

    [Theory]
    [InlineData("jellybot.ready", true)]
    [InlineData("friends.watched", true)]
    [InlineData("message", false)]
    [InlineData("Jellybot", false)]
    [InlineData("", false)]
    [InlineData("a..b", false)]
    public void Send_type_is_validated(string type, bool valid) =>
        Assert.Equal(valid, new SendInput { Type = type }.Validate() == null);

    private static Notification Ready(Guid itemId, Guid? seriesId = null) =>
        new() { Type = NotificationTypes.JellyBotReady, ItemId = itemId, SeriesId = seriesId, Kind = seriesId == null ? "Movie" : "NewEpisodes" };

    private static Notification Books(string type, Guid itemId, params string[] units) =>
        new() { Type = type, ItemId = itemId, Kind = "NewBooks", BookUnits = units.ToList(), Count = units.Length };

    private static Notification New(Guid seriesId, params int[] episodes) => new()
    {
        Type = NotificationTypes.LibraryNew, ItemId = seriesId, SeriesId = seriesId, Kind = "NewEpisodes",
        SeasonNumber = 1, EpisodeNumbers = episodes.ToList(), Count = episodes.Length,
    };

    private FeedPage Feed(Guid user) => _store.Feed(user, false, Now, null, null, 50);

    private ServerMessage Save(ServerMessage m) => _store.SaveMessage(m, null, Now)!;

    private IEnumerable<string?> Titles(Guid user, bool isAdmin, DateTime now) =>
        _store.Feed(user, isAdmin, now, null, null, 50).Items.Where(i => i.Type == NotificationTypes.Message).Select(i => i.Title);
}

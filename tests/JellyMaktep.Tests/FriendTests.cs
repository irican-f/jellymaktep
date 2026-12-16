using JellyMaktep.Friends;
using JellyMaktep.Notifications;
using JellyMaktep.Reviews;

namespace JellyMaktep.Tests;

public sealed class FriendTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jellymaktep-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FriendStore _store;
    private readonly Guid _tom = Guid.NewGuid();
    private readonly Guid _lea = Guid.NewGuid();

    public FriendTests() => _store = new FriendStore(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Request_then_accept_makes_a_mutual_friendship()
    {
        Assert.Equal(RequestOutcome.Requested, _store.Request(_tom, _lea, Now));
        Assert.Equal(RequestOutcome.AlreadySent, _store.Request(_tom, _lea, Now));
        Assert.Equal(Relation.Sent, _store.RelationOf(_tom, _lea, Now));
        Assert.Equal(Relation.Received, _store.RelationOf(_lea, _tom, Now));
        Assert.False(_store.CanSee(_lea, _tom, Now));
        Assert.False(_store.Accept(_tom, _lea, Now)); // only the receiver accepts

        Assert.True(_store.Accept(_lea, _tom, Now.AddHours(1)));

        Assert.Equal(Relation.Friend, _store.RelationOf(_tom, _lea, Now));
        Assert.Equal(Relation.Friend, _store.RelationOf(_lea, _tom, Now));
        Assert.True(_store.CanSee(_tom, _lea, Now) && _store.CanSee(_lea, _tom, Now));
        Assert.Equal(Now.AddHours(1), _store.FriendsSince(_tom, _lea, Now));
        Assert.Equal(_lea, Assert.Single(new FriendStore(_folder).Lists(_tom, Now).Friends).UserId);
        Assert.Equal(RequestOutcome.AlreadyFriends, _store.Request(_lea, _tom, Now));

        Assert.True(_store.Remove(_lea, _tom, Now));
        Assert.Equal(Relation.None, _store.RelationOf(_tom, _lea, Now));
        Assert.False(_store.Remove(_lea, _tom, Now));
    }

    [Fact]
    public void Asking_someone_who_asked_you_accepts()
    {
        _store.Request(_tom, _lea, Now);
        Assert.Equal(RequestOutcome.Accepted, _store.Request(_lea, _tom, Now));
        Assert.Equal(Relation.Friend, _store.RelationOf(_tom, _lea, Now));
        Assert.Single(_store.Lists(_lea, Now).Friends);
    }

    [Fact]
    public void Cancel_removes_a_pending_request()
    {
        _store.Request(_tom, _lea, Now);
        Assert.False(_store.Cancel(_lea, _tom, Now));
        Assert.True(_store.Cancel(_tom, _lea, Now));
        Assert.Equal(Relation.None, _store.RelationOf(_lea, _tom, Now));
        Assert.Equal(RequestOutcome.Requested, _store.Request(_tom, _lea, Now)); // no block after a cancel
    }

    [Fact]
    public void Decline_is_discreet_and_blocks_for_30_days()
    {
        _store.Request(_tom, _lea, Now);
        Assert.True(_store.Decline(_lea, _tom, Now));

        // Tom still sees it sent; Léa sees nothing.
        Assert.Equal(Relation.Sent, _store.RelationOf(_tom, _lea, Now));
        Assert.Equal(Relation.None, _store.RelationOf(_lea, _tom, Now));
        Assert.Single(_store.Lists(_tom, Now).Sent);
        Assert.Empty(_store.Lists(_lea, Now).Received);
        Assert.False(_store.Accept(_lea, _tom, Now));

        // Cancel, then ask again: silently "sent" again, Léa is not asked.
        Assert.True(_store.Cancel(_tom, _lea, Now));
        Assert.Equal(Relation.None, _store.RelationOf(_tom, _lea, Now));
        Assert.Equal(RequestOutcome.AlreadySent, _store.Request(_tom, _lea, Now.AddDays(29)));
        Assert.Equal(Relation.Sent, _store.RelationOf(_tom, _lea, Now.AddDays(29)));
        Assert.Empty(_store.Lists(_lea, Now.AddDays(29)).Received);

        // After 30 days the decline is forgotten: Tom's request vanishes and a new one reaches Léa.
        Assert.Equal(Relation.None, _store.RelationOf(_tom, _lea, Now.AddDays(30)));
        Assert.Equal(RequestOutcome.Requested, _store.Request(_tom, _lea, Now.AddDays(30)));
        Assert.Equal(Relation.Received, _store.RelationOf(_lea, _tom, Now.AddDays(30)));
    }

    [Fact]
    public void The_decliner_asking_back_makes_friends()
    {
        _store.Request(_tom, _lea, Now);
        _store.Decline(_lea, _tom, Now);
        Assert.Equal(RequestOutcome.Accepted, _store.Request(_lea, _tom, Now.AddDays(1)));
        Assert.Equal(Relation.Friend, _store.RelationOf(_tom, _lea, Now.AddDays(1)));
    }

    [Fact]
    public void Self_request_is_refused()
    {
        Assert.Throws<ArgumentException>(() => _store.Request(_tom, _tom, Now));
    }

    [Fact]
    public void Friend_sees_only_titles_both_can_access()
    {
        var reviews = new ReviewStore(Path.Combine(_folder, "reviews"));
        var both = Movie("Alien", "348");
        var onlyLea = Movie("Heat", "949");
        reviews.Put(_lea, both, 9, "great", Now);
        reviews.Put(_lea, onlyLea, 7, null, Now);

        var shared = reviews.ListShared(_lea, new FakeLookup(both, onlyLea), new FakeLookup(both));
        Assert.Equal(both.Id, Assert.Single(shared).Item.Id);
        Assert.Equal("great", shared[0].Review.Comment);

        // A title Léa lost access to is gone even if the viewer still has it.
        Assert.Empty(reviews.ListShared(_lea, new FakeLookup(), new FakeLookup(both, onlyLea)));
    }

    [Fact]
    public void Their_score_and_date_sorts()
    {
        var items = new[] { ("Jaws", 9, Now.AddDays(2)), ("Alien", 9, Now), ("Up", 5, Now.AddDays(5)) };
        Assert.Equal(["Alien", "Jaws", "Up"], MyScoreOrder.Rated(items, x => x.Item2, x => x.Item1, descending: true).Select(x => x.Item1));
        Assert.Equal(["Up", "Jaws", "Alien"], MyScoreOrder.Rated(items, x => x.Item3, x => x.Item1, descending: true).Select(x => x.Item1));
        Assert.Equal(["Alien", "Jaws", "Up"], MyScoreOrder.Rated(items, x => x.Item3, x => x.Item1, descending: false).Select(x => x.Item1));
    }

    [Fact]
    public void Friend_notifications_are_marked_read_by_the_other_users_id()
    {
        var bus = new NotificationStore(Path.Combine(_folder, "notifications"));
        var request = bus.Add(_lea, new Notification { Type = NotificationTypes.FriendRequest, UserId = _tom, Name = "Tom" }, Now)!;
        bus.Add(_lea, new Notification { Type = NotificationTypes.FriendRequest, UserId = Guid.NewGuid(), Name = "Max" }, Now);
        Assert.Equal(_tom, bus.Feed(_lea, false, Now, null, null, 50).Items.Single(i => i.Id == request.Id).UserId);

        bus.MarkReadByKey(_lea, _tom);

        var feed = bus.Feed(_lea, false, Now, null, null, 50);
        Assert.True(feed.Items.Single(i => i.UserId == _tom).Read);
        Assert.Equal(1, feed.UnreadCount);
    }

    private static LibraryItem Movie(string name, string tmdb) =>
        new(Guid.NewGuid(), "Movie", name, new Dictionary<string, string> { ["Tmdb"] = tmdb });

    private sealed class FakeLookup(params LibraryItem[] items) : IItemLookup
    {
        public LibraryItem? Get(Guid itemId) => items.FirstOrDefault(i => i.Id == itemId);

        public LibraryItem? FindByKey(string key, string itemType) =>
            items.FirstOrDefault(i => i.Type == itemType && ReviewRules.KeyFor(i) == key);
    }
}

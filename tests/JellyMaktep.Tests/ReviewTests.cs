using JellyMaktep.Reviews;

namespace JellyMaktep.Tests;

public sealed class ReviewTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jellymaktep-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ReviewStore _store;

    public ReviewTests() => _store = new ReviewStore(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(10, true)]
    [InlineData(11, false)]
    [InlineData(-3, false)]
    public void Score_must_be_1_to_10(int score, bool valid)
    {
        Assert.Equal(valid, ReviewRules.IsValidScore(score));
        if (!valid)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => _store.Put(Guid.NewGuid(), Movie(), score, null, Now));
        }
    }

    [Fact]
    public void Comment_over_2000_chars_is_refused()
    {
        _store.Put(Guid.NewGuid(), Movie(), 5, new string('a', 2000), Now);
        Assert.Throws<ArgumentOutOfRangeException>(() => _store.Put(Guid.NewGuid(), Movie(), 5, new string('a', 2001), Now));
    }

    // The plugin mirrors only Rating = score; Jellyfin derives Likes from it (>= 6.5).
    // So 5-6 read as not liked: Jellyfin 12 cannot store a rating with Likes = null.
    [Theory]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    [InlineData(7, true)]
    [InlineData(10, true)]
    public void Mirrored_rating_gives_likes(int score, bool likes)
    {
        var data = new MediaBrowser.Controller.Entities.UserItemData { Key = "k", Rating = score };
        Assert.Equal(score, data.Rating);
        Assert.Equal(likes, data.Likes);
        data.Rating = null;
        Assert.Null(data.Likes);
    }

    [Fact]
    public void Key_prefers_tmdb_then_imdb_then_item_id()
    {
        var id = Guid.NewGuid();
        Assert.Equal("tmdb:603", ReviewRules.KeyFor(new LibraryItem(id, "Movie", "M", Ids(("Tmdb", "603"), ("Imdb", "tt0133093")))));
        Assert.Equal("imdb:tt0133093", ReviewRules.KeyFor(new LibraryItem(id, "Movie", "M", Ids(("Imdb", "tt0133093")))));
        Assert.Equal("item:" + id.ToString("N"), ReviewRules.KeyFor(new LibraryItem(id, "Movie", "M", Ids())));
    }

    [Fact]
    public void A_user_never_sees_another_users_review()
    {
        var item = Movie();
        var lookup = new FakeLookup(item);
        var alice = Guid.NewGuid();
        var bob = Guid.NewGuid();

        _store.Put(alice, item, 9, "secret", Now);

        Assert.NotNull(_store.Get(alice, item));
        Assert.Null(_store.Get(bob, item));
        Assert.Empty(_store.List(bob, lookup));
        Assert.False(_store.Delete(bob, item.Id, item));
        Assert.Single(_store.List(alice, lookup));
    }

    [Fact]
    public void Review_follows_the_title_to_its_new_item_id()
    {
        var user = Guid.NewGuid();
        var before = Movie();
        _store.Put(user, before, 8, "great", Now);

        // The file was replaced: same TMDB id, new item id, old item gone.
        var after = before with { Id = Guid.NewGuid() };
        var lookup = new FakeLookup(after);

        var listed = Assert.Single(_store.List(user, lookup));
        Assert.Equal(after.Id, listed.Item.Id);
        Assert.Equal(after.Id, listed.Review.ItemId);
        Assert.Equal("great", _store.Get(user, after)?.Comment);

        // The hint was refreshed on disk: a fresh store reads the new id.
        Assert.Equal(after.Id, Assert.Single(new ReviewStore(_folder).List(user, lookup)).Review.ItemId);
    }

    [Fact]
    public void Same_tmdb_id_on_a_series_is_another_title()
    {
        var user = Guid.NewGuid();
        var movie = Movie();
        _store.Put(user, movie, 8, null, Now);
        var series = new LibraryItem(Guid.NewGuid(), "Series", "Show", movie.ProviderIds);

        Assert.Null(_store.Get(user, series));
        Assert.Empty(_store.List(user, new FakeLookup(series)));
    }

    [Fact]
    public void Missing_items_are_skipped_but_kept()
    {
        var user = Guid.NewGuid();
        var item = Movie();
        _store.Put(user, item, 3, null, Now);

        Assert.Empty(_store.List(user, new FakeLookup()));
        Assert.Single(_store.List(user, new FakeLookup(item)));
    }

    [Fact]
    public void Update_keeps_created_at()
    {
        var user = Guid.NewGuid();
        var item = Movie();
        _store.Put(user, item, 3, null, Now);
        var updated = _store.Put(user, item, 9, "changed my mind", Now.AddDays(1));

        Assert.Equal(Now, updated.CreatedAt);
        Assert.Equal(Now.AddDays(1), updated.UpdatedAt);
        Assert.Single(_store.List(user, new FakeLookup(item)));
    }

    [Fact]
    public void MyScore_pages_rated_by_score_then_unrated_tail_with_full_pages()
    {
        // Rated: score, ties by name. Unrated: already by name (Jellyfin sorts the tail).
        var rated = MyScoreOrder.Rated(
            new[] { ("Jaws", 2), ("Alien", 9), ("Heat", 9), ("Up", 5) }, x => x.Item2, x => x.Item1, descending: true)
            .Select(x => x.Item1).ToList();
        Assert.Equal(["Alien", "Heat", "Up", "Jaws"], rated);
        string[] unrated = ["Fargo", "Gravity", "Psycho"];

        // Walk every page of 3 the way the endpoint composes them.
        var seen = new List<string>();
        for (var start = 0; start < rated.Count + unrated.Length; start += 3)
        {
            var (skip, take, unratedStart, unratedLimit) = MyScoreOrder.Window(rated.Count, start, 3);
            var page = rated.Skip(skip).Take(take).Concat(unrated.Skip(unratedStart).Take(unratedLimit ?? int.MaxValue)).ToList();
            Assert.True(page.Count == 3 || start + page.Count == 7, $"page at {start} is not full");
            seen.AddRange(page);
        }

        Assert.Equal(["Alien", "Heat", "Up", "Jaws", "Fargo", "Gravity", "Psycho"], seen);
        Assert.Equal((4, 0, 6, null), MyScoreOrder.Window(4, 10, null)); // no limit: rest of the tail
        Assert.Equal(["Jaws", "Up", "Alien", "Heat"], MyScoreOrder.Rated(
            new[] { ("Jaws", 2), ("Alien", 9), ("Heat", 9), ("Up", 5) }, x => x.Item2, x => x.Item1, descending: false).Select(x => x.Item1));
    }

    private static LibraryItem Movie() => new(Guid.NewGuid(), "Movie", "The Matrix", Ids(("Tmdb", "603"), ("Imdb", "tt0133093")));

    private static Dictionary<string, string> Ids(params (string Key, string Value)[] ids) => ids.ToDictionary(i => i.Key, i => i.Value);

    private sealed class FakeLookup(params LibraryItem[] items) : IItemLookup
    {
        public LibraryItem? Get(Guid itemId) => items.FirstOrDefault(i => i.Id == itemId);

        public LibraryItem? FindByKey(string key, string itemType) =>
            items.FirstOrDefault(i => i.Type == itemType && ReviewRules.KeyFor(i) == key);
    }
}

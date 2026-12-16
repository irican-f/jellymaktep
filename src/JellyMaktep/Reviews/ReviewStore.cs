using System.Text.Json;

namespace JellyMaktep.Reviews;

/// <summary>One stored review. Keyed by <see cref="Key"/>; <see cref="ItemId"/> is only the last known item.</summary>
public sealed class Review
{
    public string Key { get; set; } = string.Empty;

    public Guid ItemId { get; set; }

    /// <summary>"Movie" or "Series": a TMDB id is only unique within one of them.</summary>
    public string ItemType { get; set; } = string.Empty;

    public Dictionary<string, string> ProviderIds { get; set; } = new();

    public int Score { get; set; }

    public string? Comment { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>A movie or series as the calling user sees it.</summary>
public sealed record LibraryItem(Guid Id, string Type, string Name, IReadOnlyDictionary<string, string> ProviderIds);

/// <summary>The library seen by one user: only movies and series that user can access.</summary>
public interface IItemLookup
{
    LibraryItem? Get(Guid itemId);

    LibraryItem? FindByKey(string key, string itemType);
}

public static class ReviewRules
{
    public const int MaxCommentLength = 2000;

    public static bool IsValidScore(int score) => score is >= 1 and <= 10;

    /// <summary>tmdb:&lt;id&gt;, else imdb:&lt;id&gt;, else item:&lt;item id&gt;.</summary>
    public static string KeyFor(LibraryItem item)
    {
        foreach (var provider in new[] { "Tmdb", "Imdb" })
        {
            var id = item.ProviderIds.FirstOrDefault(p => string.Equals(p.Key, provider, StringComparison.OrdinalIgnoreCase)).Value;
            if (!string.IsNullOrWhiteSpace(id))
            {
                return provider.ToLowerInvariant() + ":" + id.Trim();
            }
        }

        return "item:" + item.Id.ToString("N");
    }
}

/// <summary>
/// Reviews in one JSON file per user, written atomically (temp file, then rename).
/// </summary>
public sealed class ReviewStore
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    // ponytail: one global lock for every user's file; per-user locks if contention ever shows up.
    private readonly Lock _gate = new();
    private readonly string _folder;

    public ReviewStore(string folder) => _folder = folder;

    public Review? Get(Guid userId, LibraryItem item)
    {
        lock (_gate)
        {
            var reviews = Load(userId);
            var review = reviews.FirstOrDefault(r => Matches(r, item));
            if (review != null && Refresh(review, item))
            {
                Save(userId, reviews);
            }

            return review;
        }
    }

    public Review Put(Guid userId, LibraryItem item, int score, string? comment, DateTime now)
    {
        if (!ReviewRules.IsValidScore(score))
        {
            throw new ArgumentOutOfRangeException(nameof(score));
        }

        if (comment?.Length > ReviewRules.MaxCommentLength)
        {
            throw new ArgumentOutOfRangeException(nameof(comment));
        }

        lock (_gate)
        {
            var reviews = Load(userId);
            var createdAt = reviews.Where(r => Matches(r, item)).Select(r => (DateTime?)r.CreatedAt).Min() ?? now;
            reviews.RemoveAll(r => Matches(r, item));
            var review = new Review
            {
                ItemId = item.Id,
                Score = score,
                Comment = string.IsNullOrWhiteSpace(comment) ? null : comment,
                CreatedAt = createdAt,
                UpdatedAt = now,
            };
            Refresh(review, item);
            reviews.Add(review);
            Save(userId, reviews);
            return review;
        }
    }

    /// <summary>Removes the review of the item (by key, or by the item id hint when the item is gone).</summary>
    public bool Delete(Guid userId, Guid itemId, LibraryItem? item)
    {
        lock (_gate)
        {
            var reviews = Load(userId);
            var removed = reviews.RemoveAll(r => r.ItemId == itemId || (item != null && Matches(r, item)));
            if (removed > 0)
            {
                Save(userId, reviews);
            }

            return removed > 0;
        }
    }

    /// <summary>
    /// Every review whose title still exists and is accessible, resolved to its current item.
    /// The others are skipped but kept on disk.
    /// </summary>
    public List<(Review Review, LibraryItem Item)> List(Guid userId, IItemLookup lookup)
    {
        lock (_gate)
        {
            var reviews = Load(userId);
            var result = new List<(Review, LibraryItem)>();
            var changed = false;
            foreach (var review in reviews)
            {
                var item = Resolve(review, lookup);
                if (item == null || result.Any(x => x.Item2.Id == item.Id))
                {
                    continue;
                }

                changed |= Refresh(review, item);
                result.Add((review, item));
            }

            if (changed)
            {
                Save(userId, reviews);
            }

            return result;
        }
    }

    /// <summary>
    /// The owner's reviews as another user may see them: titles the owner can access (resolved with
    /// <paramref name="ownerLookup"/>) that the viewer can access too.
    /// </summary>
    public List<(Review Review, LibraryItem Item)> ListShared(Guid ownerId, IItemLookup ownerLookup, IItemLookup viewerLookup) =>
        List(ownerId, ownerLookup).Where(x => viewerLookup.Get(x.Item.Id) != null).ToList();

    /// <summary>The item id hint first, then the provider key among movies/series of the same type.</summary>
    internal static LibraryItem? Resolve(Review review, IItemLookup lookup)
    {
        var item = lookup.Get(review.ItemId);
        if (item != null && Matches(review, item))
        {
            return item;
        }

        return review.Key.StartsWith("item:", StringComparison.Ordinal) ? null : lookup.FindByKey(review.Key, review.ItemType);
    }

    private static bool Matches(Review review, LibraryItem item) =>
        review.ItemType == item.Type && (review.ItemId == item.Id || review.Key == ReviewRules.KeyFor(item));

    /// <summary>Points the review at the item's current id and key; true when anything changed.</summary>
    private static bool Refresh(Review review, LibraryItem item)
    {
        var key = ReviewRules.KeyFor(item);
        if (review.ItemId == item.Id && review.Key == key && review.ItemType == item.Type)
        {
            return false;
        }

        review.ItemId = item.Id;
        review.Key = key;
        review.ItemType = item.Type;
        review.ProviderIds = new Dictionary<string, string>(item.ProviderIds);
        return true;
    }

    private string PathFor(Guid userId) => Path.Combine(_folder, userId.ToString("N") + ".json");

    private List<Review> Load(Guid userId)
    {
        var path = PathFor(userId);
        if (!File.Exists(path))
        {
            return new List<Review>();
        }

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<List<Review>>(stream, Json) ?? new List<Review>();
    }

    private void Save(Guid userId, List<Review> reviews)
    {
        Directory.CreateDirectory(_folder);
        var path = PathFor(userId);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(reviews, Json));
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>
/// "My score" order: my rated titles first (by score, ties by sort name), then the unrated tail.
/// Pages run across the seam, so every page but the last is full.
/// </summary>
public static class MyScoreOrder
{
    /// <summary>By the key (a score, a date), ties by sort name.</summary>
    public static List<T> Rated<T, TKey>(IEnumerable<T> items, Func<T, TKey> score, Func<T, string?> sortName, bool descending)
    {
        var byScore = descending ? items.OrderByDescending(score) : items.OrderBy(score);
        return byScore.ThenBy(i => sortName(i) ?? string.Empty, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Which rated items a page shows, and which window of the unrated tail follows them.</summary>
    public static (int RatedSkip, int RatedTake, int UnratedStart, int? UnratedLimit) Window(int ratedCount, int startIndex, int? limit)
    {
        var ratedSkip = Math.Min(startIndex, ratedCount);
        var ratedTake = Math.Min(ratedCount - ratedSkip, limit ?? int.MaxValue);
        return (ratedSkip, ratedTake, Math.Max(0, startIndex - ratedCount), limit - ratedTake);
    }
}

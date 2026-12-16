using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using System.Security.Claims;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Data;
using JellyMaktep.Friends;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace JellyMaktep.Reviews;

/// <summary>The calling user's own reviews. Never takes a user id from the request.</summary>
[ApiController]
[Route("JellyMaktep/Reviews")]
[Produces(MediaTypeNames.Application.Json)]
[Authorize]
public sealed class ReviewsController : ControllerBase
{
    private readonly ReviewStore _store;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userDataManager;
    private readonly IDtoService _dtoService;
    private readonly FriendStore _friends;

    public ReviewsController(ReviewStore store, ILibraryManager libraryManager, IUserManager userManager, IUserDataManager userDataManager, IDtoService dtoService, FriendStore friends)
    {
        _friends = friends;
        _dtoService = dtoService;
        _store = store;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
    }

    /// <summary>My review of a movie or series.</summary>
    [HttpGet("{itemId:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<ReviewDto> GetReview([FromRoute, Required] Guid itemId)
    {
        if (CurrentUser() is not { } user)
        {
            return Unauthorized();
        }

        var item = new ItemLookup(_libraryManager, user).Get(itemId);
        var review = item == null ? null : _store.Get(user.Id, item);
        return review == null ? NotFound() : ReviewDto.From(review);
    }

    /// <summary>Creates or updates my review, and mirrors the score into my Jellyfin user data.</summary>
    [HttpPut("{itemId:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<ReviewDto> PutReview([FromRoute, Required] Guid itemId, [FromBody, Required] ReviewInput input)
    {
        if (CurrentUser() is not { } user)
        {
            return Unauthorized();
        }

        if (!ReviewRules.IsValidScore(input.Score))
        {
            return BadRequest("Score must be a whole number from 1 to 10.");
        }

        if (input.Comment?.Length > ReviewRules.MaxCommentLength)
        {
            return BadRequest($"Comment must be at most {ReviewRules.MaxCommentLength} characters.");
        }

        var item = new ItemLookup(_libraryManager, user).Get(itemId);
        if (item == null)
        {
            return BadRequest("Only a movie or series you can access can be reviewed.");
        }

        var review = _store.Put(user.Id, item, input.Score, input.Comment, DateTime.UtcNow);
        Mirror(user, item.Id, review.Score);
        return ReviewDto.From(review);
    }

    /// <summary>Deletes my review and clears the mirrored score.</summary>
    [HttpDelete("{itemId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult DeleteReview([FromRoute, Required] Guid itemId)
    {
        if (CurrentUser() is not { } user)
        {
            return Unauthorized();
        }

        var item = new ItemLookup(_libraryManager, user).Get(itemId);
        if (!_store.Delete(user.Id, itemId, item))
        {
            return NotFound();
        }

        if (item != null)
        {
            Mirror(user, item.Id, null);
        }

        return NoContent();
    }

    /// <summary>My reviews, paged. Titles that are gone or no longer accessible are skipped.</summary>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<ReviewsPage> GetReviews([FromQuery] string order = "recent", [FromQuery] int startIndex = 0, [FromQuery] int? limit = null)
    {
        if (CurrentUser() is not { } user)
        {
            return Unauthorized();
        }

        if (order is not ("recent" or "score") || startIndex < 0 || limit < 0)
        {
            return BadRequest("order is recent or score; startIndex and limit are not negative.");
        }

        var all = _store.List(user.Id, new ItemLookup(_libraryManager, user)).Select(x => x.Review);
        var sorted = order == "score"
            ? all.OrderByDescending(r => r.Score).ThenByDescending(r => r.UpdatedAt).ToList()
            : all.OrderByDescending(r => r.UpdatedAt).ToList();
        var page = sorted.Skip(startIndex).Take(limit ?? int.MaxValue).Select(ReviewDto.From).ToList();
        return new ReviewsPage(page, sorted.Count, startIndex);
    }

    /// <summary>Every current item id I rated with its score, by score then title. For library sorts and filters.</summary>
    [HttpGet("Ids")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<RatedItem>> GetRatedIds()
    {
        if (CurrentUser() is not { } user)
        {
            return Unauthorized();
        }

        return _store.List(user.Id, new ItemLookup(_libraryManager, user))
            .OrderByDescending(x => x.Review.Score)
            .ThenBy(x => x.Item.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => new RatedItem(x.Item.Id, x.Review.Score))
            .ToList();
    }

    /// <summary>
    /// Jellyfin's GET /Items for the caller, plus reviewFilter=rated|unrated and sortBy=MyScore
    /// (my rated titles by score, ties by SortName, then the unrated ones by SortName).
    /// reviewsOf=&lt;userId&gt; (myself or a friend): only the titles that user rated and I can access too,
    /// sortable by TheirScore or DateRated (ties by SortName) besides Jellyfin's sorts.
    /// Lists take repeated keys or comma separated values (pipe for genres, tags, officialRatings, studios).
    /// </summary>
    [HttpGet("/JellyMaktep/Items")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult<QueryResult<BaseItemDto>> GetItems(
        [FromQuery] Guid? parentId,
        [FromQuery] string[]? includeItemTypes,
        [FromQuery] string[]? excludeItemTypes,
        [FromQuery] bool? recursive,
        [FromQuery] string? searchTerm,
        [FromQuery] string[]? genres,
        [FromQuery] string[]? genreIds,
        [FromQuery] string[]? tags,
        [FromQuery] string[]? officialRatings,
        [FromQuery] string[]? years,
        [FromQuery] string[]? studios,
        [FromQuery] string[]? studioIds,
        [FromQuery] string[]? filters,
        [FromQuery] bool? isFavorite,
        [FromQuery] bool? isPlayed,
        [FromQuery] bool? isMissing,
        [FromQuery] bool? collapseBoxSetItems,
        [FromQuery] string? nameStartsWith,
        [FromQuery] string? nameStartsWithOrGreater,
        [FromQuery] string? nameLessThan,
        [FromQuery] double? minCommunityRating,
        [FromQuery] string[]? sortBy,
        [FromQuery] string[]? sortOrder,
        [FromQuery] int? startIndex,
        [FromQuery] int? limit,
        [FromQuery] string[]? fields,
        [FromQuery] bool? enableUserData,
        [FromQuery] int? imageTypeLimit,
        [FromQuery] string[]? enableImageTypes,
        [FromQuery] bool? enableImages = true,
        [FromQuery] bool enableTotalRecordCount = true,
        [FromQuery] string? reviewFilter = null,
        [FromQuery] Guid? reviewsOf = null)
    {
        if (CurrentUser() is not { } user)
        {
            return Unauthorized();
        }

        if (reviewFilter is not (null or "rated" or "unrated") || startIndex < 0 || limit < 0)
        {
            return BadRequest("reviewFilter is rated or unrated; startIndex and limit are not negative.");
        }

        try
        {
            var sortNames = List(sortBy, ',');
            var orders = Enums<SortOrder>(sortOrder);
            // Sorts done here, not by Jellyfin: the first one given wins, the others are Jellyfin's.
            string[] custom = ["MyScore", "TheirScore", "DateRated"];
            bool IsCustom(string n) => custom.Contains(n, StringComparer.OrdinalIgnoreCase);
            var customAt = sortNames.FindIndex(IsCustom);
            var customName = customAt < 0 ? null : custom.First(c => string.Equals(c, sortNames[customAt], StringComparison.OrdinalIgnoreCase));
            var myScoreAt = customName == "MyScore" ? customAt : -1;
            var customDescending = customAt < 0 || (customAt < orders.Length ? orders[customAt] : orders.FirstOrDefault(SortOrder.Descending)) == SortOrder.Descending;
            var orderBy = sortNames.Where(n => !IsCustom(n)).Select(Enum.Parse<ItemSortBy>).ToArray();
            if (customName is "TheirScore" or "DateRated" && reviewsOf == null)
            {
                return BadRequest("sortBy TheirScore and DateRated need reviewsOf.");
            }

            if (reviewsOf != null && (reviewFilter != null || myScoreAt >= 0))
            {
                return BadRequest("reviewsOf does not combine with reviewFilter or sortBy MyScore.");
            }
            var orderByWithOrders = orderBy.Select((by, i) => (by, i < orders.Length ? orders[i] : orders.FirstOrDefault(SortOrder.Ascending))).ToArray();

            var dtoOptions = new DtoOptions { Fields = Enums<ItemFields>(fields), EnableImages = enableImages ?? true };
            if (imageTypeLimit.HasValue)
            {
                dtoOptions.ImageTypeLimit = imageTypeLimit.Value;
            }

            if (enableUserData.HasValue)
            {
                dtoOptions.EnableUserData = enableUserData.Value;
            }

            if (enableImageTypes?.Length > 0)
            {
                dtoOptions.ImageTypes = Enums<ImageType>(enableImageTypes);
            }

            var parent = parentId is { } pid ? _libraryManager.GetItemById(pid) : null;
            var folder = parent as Folder ?? _libraryManager.GetUserRootFolder();
            if (folder is not UserRootFolder && !folder.IsVisible(user))
            {
                return Forbid();
            }

            var types = Enums<BaseItemKind>(includeItemTypes);
            var itemFilters = Enums<ItemFilter>(filters);

            // Same fields as Jellyfin's ItemsController, built fresh per sub-query.
            InternalItemsQuery Query()
            {
                var q = new InternalItemsQuery(user)
                {
                    ParentId = parentId ?? Guid.Empty,
                    IncludeItemTypes = types,
                    ExcludeItemTypes = Enums<BaseItemKind>(excludeItemTypes),
                    Recursive = recursive ?? (folder is ICollectionFolder && types.Length > 0),
                    SearchTerm = searchTerm,
                    Genres = List(genres, '|'),
                    GenreIds = Guids(genreIds),
                    Tags = List(tags, '|').ToArray(),
                    OfficialRatings = List(officialRatings, '|').ToArray(),
                    Years = List(years, ',').Select(int.Parse).ToArray(),
                    StudioIds = Guids(studioIds).Concat(List(studios, '|').Select(StudioId).OfType<Guid>()).ToArray(),
                    IsFavorite = isFavorite,
                    IsPlayed = isPlayed,
                    IsMissing = isMissing,
                    CollapseBoxSetItems = collapseBoxSetItems,
                    NameStartsWith = nameStartsWith,
                    NameStartsWithOrGreater = nameStartsWithOrGreater,
                    NameLessThan = nameLessThan,
                    MinCommunityRating = minCommunityRating,
                    EnableTotalRecordCount = enableTotalRecordCount,
                    DtoOptions = dtoOptions,
                };
                q.ApplyFilters(itemFilters);
                if (user.GetPreferenceValues<UnratedItem>(PreferenceKind.BlockUnratedItems) is { Length: > 0 } blocked)
                {
                    q.BlockUnratedItems = blocked;
                }

                if (!string.IsNullOrWhiteSpace(searchTerm))
                {
                    q.CollapseBoxSetItems = false;
                }

                return q;
            }

            if (reviewsOf is { } ownerId)
            {
                var owner = _friends.CanSee(user.Id, ownerId, DateTime.UtcNow) ? _userManager.GetUserById(ownerId) : null;
                if (owner == null)
                {
                    return _userManager.GetUserById(ownerId) == null ? NotFound() : Forbid();
                }

                var theirs = _store.ListShared(owner.Id, new ItemLookup(_libraryManager, owner), new ItemLookup(_libraryManager, user))
                    .ToDictionary(x => x.Item.Id, x => x.Review);
                if (theirs.Count == 0)
                {
                    return new QueryResult<BaseItemDto>(startIndex, 0, []);
                }

                var q = Query();
                q.ItemIds = theirs.Keys.ToArray();
                q.Recursive = true;
                if (customName == null)
                {
                    q.OrderBy = orderByWithOrders;
                    q.StartIndex = startIndex;
                    q.Limit = limit;
                    var result = folder.GetItems(q);
                    return new QueryResult<BaseItemDto>(startIndex, result.TotalRecordCount, _dtoService.GetBaseItemDtos(result.Items, dtoOptions, user));
                }

                // At most one item per review: sorted and paged here.
                var found = folder.GetItems(q).Items;
                var sorted = customName == "TheirScore"
                    ? MyScoreOrder.Rated(found, i => theirs[i.Id].Score, i => i.SortName, customDescending)
                    : MyScoreOrder.Rated(found, i => theirs[i.Id].UpdatedAt, i => i.SortName, customDescending);
                var theirPage = sorted.Skip(startIndex ?? 0).Take(limit ?? int.MaxValue).ToList();
                return new QueryResult<BaseItemDto>(startIndex, sorted.Count, _dtoService.GetBaseItemDtos(theirPage, dtoOptions, user));
            }

            var reviews = reviewFilter == null && myScoreAt < 0
                ? []
                : _store.List(user.Id, new ItemLookup(_libraryManager, user));
            var rated = reviews.Select(x => x.Item.Id).ToArray();
            var scores = reviews.ToDictionary(x => x.Item.Id, x => x.Review.Score);
            var start = startIndex ?? 0;

            if (reviewFilter == "rated" && rated.Length == 0)
            {
                return new QueryResult<BaseItemDto>(startIndex, 0, []);
            }

            if (myScoreAt < 0 || reviewFilter == "unrated")
            {
                // Plain Jellyfin query, paged by Jellyfin; MyScore on unrated titles is just SortName.
                var q = Query();
                q.OrderBy = myScoreAt < 0 ? orderByWithOrders : [(ItemSortBy.SortName, SortOrder.Ascending)];
                q.StartIndex = startIndex;
                q.Limit = limit;
                if (reviewFilter == "rated")
                {
                    q.ItemIds = rated;
                }
                else if (reviewFilter == "unrated")
                {
                    q.ExcludeItemIds = rated;
                }

                var result = folder.GetItems(q);
                return new QueryResult<BaseItemDto>(startIndex, result.TotalRecordCount, _dtoService.GetBaseItemDtos(result.Items, dtoOptions, user));
            }

            // MyScore: my rated titles matching the filters, sorted here (at most one per review)...
            var ratedQuery = Query();
            ratedQuery.ItemIds = rated;
            var ratedItems = rated.Length == 0
                ? []
                : MyScoreOrder.Rated(folder.GetItems(ratedQuery).Items, i => scores[i.Id], i => i.SortName, customDescending);
            var (ratedSkip, ratedTake, unratedStart, unratedLimit) = MyScoreOrder.Window(ratedItems.Count, start, limit);
            var page = ratedItems.Skip(ratedSkip).Take(ratedTake).ToList();
            var total = ratedItems.Count;

            // ...then the unrated tail by name, paged by Jellyfin.
            if (reviewFilter != "rated")
            {
                var tail = Query();
                tail.ExcludeItemIds = rated;
                tail.OrderBy = [(ItemSortBy.SortName, SortOrder.Ascending)];
                tail.StartIndex = unratedStart;
                tail.Limit = unratedLimit == 0 ? 1 : unratedLimit; // only the count is needed when the page is full
                tail.EnableTotalRecordCount = true;
                var tailResult = folder.GetItems(tail);
                if (unratedLimit != 0)
                {
                    page.AddRange(tailResult.Items);
                }

                total += tailResult.TotalRecordCount;
            }

            return new QueryResult<BaseItemDto>(startIndex, total, _dtoService.GetBaseItemDtos(page, dtoOptions, user));
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return BadRequest(e.Message);
        }
    }

    private static List<string> List(string[]? values, char separator) =>
        (values ?? []).SelectMany(v => v.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();

    private static T[] Enums<T>(string[]? values)
        where T : struct, Enum =>
        List(values, ',').Select(v => Enum.Parse<T>(v, ignoreCase: true)).ToArray();

    private static Guid[] Guids(string[]? values) => List(values, ',').Select(Guid.Parse).ToArray();

    private Guid? StudioId(string name)
    {
        try
        {
            return _libraryManager.GetStudio(name)?.Id;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private User? CurrentUser()
    {
        var claim = User.FindFirst("Jellyfin-UserId")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(claim, out var id) ? _userManager.GetUserById(id) : null;
    }

    // Only Rating is written: in Jellyfin 12 Likes is derived from it (Rating >= 6.5), and setting
    // Likes would overwrite Rating with 10 or 1. So Likes reads true for 7-10 and false for 1-6.
    private void Mirror(User user, Guid itemId, int? score)
    {
        var item = _libraryManager.GetItemById(itemId);
        if (item == null)
        {
            return;
        }

        var data = _userDataManager.GetUserData(user, item);
        if (data == null)
        {
            return;
        }

        data.Rating = score;
        _userDataManager.SaveUserData(user, item, data, UserDataSaveReason.UpdateUserRating, CancellationToken.None);
    }
}

/// <summary>Movies and series visible to one user.</summary>
public sealed class ItemLookup(ILibraryManager libraryManager, User user) : IItemLookup
{
    public LibraryItem? Get(Guid itemId)
    {
        var item = libraryManager.GetItemById(itemId);
        return item is (Movie or Series) && item.IsVisibleStandalone(user) ? Map(item) : null;
    }

    public LibraryItem? FindByKey(string key, string itemType)
    {
        var parts = key.Split(':', 2);
        var provider = parts[0] switch { "tmdb" => "Tmdb", "imdb" => "Imdb", _ => null };
        if (provider == null || parts.Length < 2)
        {
            return null;
        }

        var query = new InternalItemsQuery(user)
        {
            IncludeItemTypes = [itemType == "Series" ? BaseItemKind.Series : BaseItemKind.Movie],
            Recursive = true,
            HasAnyProviderId = new Dictionary<string, string> { [provider] = parts[1] },
        };

        // The query already applies the user's library access.
        return libraryManager.GetItemList(query).Where(i => i.IsVisibleStandalone(user)).Select(Map).FirstOrDefault();
    }

    /// <summary>Every movie and series the user can access, in one query.</summary>
    public List<LibraryItem> All() =>
        libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            Recursive = true,
        }).Select(Map).ToList();

    private static LibraryItem Map(BaseItem item) =>
        new(item.Id, item is Series ? "Series" : "Movie", item.Name ?? string.Empty, item.ProviderIds ?? new Dictionary<string, string>());
}

public sealed class ReviewInput
{
    /// <summary>Whole points from 1 to 10.</summary>
    public int Score { get; set; }

    /// <summary>Optional, at most 2000 characters.</summary>
    public string? Comment { get; set; }
}

public sealed record ReviewDto(Guid ItemId, int Score, string? Comment, DateTime CreatedAt, DateTime UpdatedAt)
{
    public static ReviewDto From(Review r) => new(r.ItemId, r.Score, r.Comment, r.CreatedAt, r.UpdatedAt);
}

public sealed record ReviewsPage(IReadOnlyList<ReviewDto> Items, int TotalCount, int StartIndex);

public sealed record RatedItem(Guid ItemId, int Score);

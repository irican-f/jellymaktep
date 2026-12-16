using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using System.Security.Claims;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using JellyMaktep.Notifications;
using JellyMaktep.Reviews;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace JellyMaktep.Friends;

/// <summary>Friend requests, friends, and what friends may see of each other (profile and reviews). Caller-scoped.</summary>
[ApiController]
[Route("JellyMaktep")]
[Produces(MediaTypeNames.Application.Json)]
[Authorize]
public sealed class FriendsController : ControllerBase
{
    public const int MinSearchLength = 2;
    public const int MaxSearchResults = 20;
    public const int MaxLookupIds = 1000;

    private readonly FriendStore _friends;
    private readonly ReviewStore _reviews;
    private readonly NotificationStore _notifications;
    private readonly NotificationCenter _center;
    private readonly IUserManager _userManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IImageProcessor _imageProcessor;

    public FriendsController(FriendStore friends, ReviewStore reviews, NotificationStore notifications, NotificationCenter center, IUserManager userManager, ILibraryManager libraryManager, IImageProcessor imageProcessor)
    {
        _friends = friends;
        _reviews = reviews;
        _notifications = notifications;
        _center = center;
        _userManager = userManager;
        _libraryManager = libraryManager;
        _imageProcessor = imageProcessor;
    }

    /// <summary>My friends, the requests I received, the requests I sent.</summary>
    [HttpGet("Friends")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<FriendsDto> GetFriends()
    {
        if (CurrentUser() is not { } me)
        {
            return Unauthorized();
        }

        var lists = _friends.Lists(me.Id, DateTime.UtcNow);
        return new FriendsDto(Cards(lists.Friends, me), Cards(lists.Received), Cards(lists.Sent));
    }

    /// <summary>Users I could befriend: enabled, not me; name contains the text.</summary>
    [HttpGet("Friends/Search")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<IReadOnlyList<UserStateDto>> Search([FromQuery] string? name)
    {
        if (CurrentUser() is not { } me)
        {
            return Unauthorized();
        }

        var text = name?.Trim() ?? string.Empty;
        if (text.Length < MinSearchLength)
        {
            return BadRequest($"name needs at least {MinSearchLength} characters.");
        }

        var now = DateTime.UtcNow;
        return _userManager.GetUsers()
            .Where(u => u.Id != me.Id && IsFindable(u) && u.Username.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(u => u.Username, StringComparer.CurrentCultureIgnoreCase)
            .Take(MaxSearchResults)
            .Select(u => State(u, _friends.RelationOf(me.Id, u.Id, now)))
            .ToList();
    }

    /// <summary>Asks a user to be my friend. Asking someone who asked me makes us friends.</summary>
    [HttpPost("Friends/Requests/{userId:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<UserStateDto> SendRequest([FromRoute, Required] Guid userId)
    {
        if (CurrentUser() is not { } me)
        {
            return Unauthorized();
        }

        if (userId == me.Id)
        {
            return BadRequest("You cannot befriend yourself.");
        }

        if (_userManager.GetUserById(userId) is not { } other || !IsFindable(other))
        {
            return NotFound();
        }

        var now = DateTime.UtcNow;
        switch (_friends.Request(me.Id, other.Id, now))
        {
            case RequestOutcome.Requested:
                Notify(other.Id, NotificationTypes.FriendRequest, me);
                break;
            case RequestOutcome.Accepted:
                Notify(other.Id, NotificationTypes.FriendAccepted, me);
                _notifications.MarkReadByKey(me.Id, other.Id);
                break;
        }

        return State(other, _friends.RelationOf(me.Id, other.Id, now));
    }

    [HttpPost("Friends/Requests/{userId:guid}/Accept")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Accept([FromRoute, Required] Guid userId)
    {
        if (CurrentUser() is not { } me)
        {
            return Unauthorized();
        }

        if (!_friends.Accept(me.Id, userId, DateTime.UtcNow))
        {
            return NotFound();
        }

        _notifications.MarkReadByKey(me.Id, userId);
        Notify(userId, NotificationTypes.FriendAccepted, me);
        return NoContent();
    }

    /// <summary>Declines quietly: the sender is not told and cannot ask again for 30 days.</summary>
    [HttpPost("Friends/Requests/{userId:guid}/Decline")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Decline([FromRoute, Required] Guid userId)
    {
        if (CurrentUser() is not { } me)
        {
            return Unauthorized();
        }

        if (!_friends.Decline(me.Id, userId, DateTime.UtcNow))
        {
            return NotFound();
        }

        _notifications.MarkReadByKey(me.Id, userId);
        return NoContent();
    }

    /// <summary>Cancels a request I sent.</summary>
    [HttpDelete("Friends/Requests/{userId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Cancel([FromRoute, Required] Guid userId)
    {
        if (CurrentUser() is not { } me)
        {
            return Unauthorized();
        }

        if (!_friends.Cancel(me.Id, userId, DateTime.UtcNow))
        {
            return NotFound();
        }

        _notifications.MarkReadByKey(userId, me.Id);
        return NoContent();
    }

    /// <summary>Ends a friendship, without telling the other.</summary>
    [HttpDelete("Friends/{userId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Remove([FromRoute, Required] Guid userId)
    {
        if (CurrentUser() is not { } me)
        {
            return Unauthorized();
        }

        return _friends.Remove(me.Id, userId, DateTime.UtcNow) ? NoContent() : NotFound();
    }

    /// <summary>A friend's (or my own) profile. The rating count is what I can see of it.</summary>
    [HttpGet("Users/{userId:guid}/Profile")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<ProfileDto> Profile([FromRoute, Required] Guid userId)
    {
        if (CurrentUser() is not { } me)
        {
            return Unauthorized();
        }

        if (Owner(me, userId) is not { } owner)
        {
            return OwnerError(userId);
        }

        var count = SharedReviews(owner, me).Count;
        return new ProfileDto(owner.Id, owner.Username, ImageTag(owner), count, owner.Id == me.Id ? null : _friends.FriendsSince(me.Id, owner.Id, DateTime.UtcNow));
    }

    /// <summary>A friend's (or my own) reviews of the given items, in that order; items without one are left out.</summary>
    [HttpPost("Users/{userId:guid}/Reviews/Lookup")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<IReadOnlyList<ReviewDto>> ReviewsLookup([FromRoute, Required] Guid userId, [FromBody, Required] ItemIdsInput input)
    {
        if (CurrentUser() is not { } me)
        {
            return Unauthorized();
        }

        if (input.ItemIds?.Count > MaxLookupIds)
        {
            return BadRequest($"At most {MaxLookupIds} ids.");
        }

        if (Owner(me, userId) is not { } owner)
        {
            return OwnerError(userId);
        }

        var byItem = SharedReviews(owner, me).ToDictionary(x => x.Item.Id, x => x.Review);
        return (input.ItemIds ?? []).Distinct()
            .Select(id => byItem.GetValueOrDefault(id))
            .OfType<Review>()
            .Select(ReviewDto.From)
            .ToList();
    }

    private List<(Review Review, LibraryItem Item)> SharedReviews(User owner, User viewer) =>
        _reviews.ListShared(owner.Id, new ItemLookup(_libraryManager, owner), new ItemLookup(_libraryManager, viewer));

    /// <summary>The user whose things I may see (myself or a friend), else null.</summary>
    private User? Owner(User me, Guid userId) =>
        _friends.CanSee(me.Id, userId, DateTime.UtcNow) ? _userManager.GetUserById(userId) : null;

    private ActionResult OwnerError(Guid userId) => _userManager.GetUserById(userId) == null ? NotFound() : Forbid();

    // "Hidden from the login screen" protects the login page of a public server, not friendships within it:
    // ignored here, or nobody on such a server could be found.
    private static bool IsFindable(User u) => !u.HasPermission(PermissionKind.IsDisabled);

    private void Notify(Guid to, string type, User from) =>
        _center.Send(to, new Notification { Type = type, UserId = from.Id, Name = from.Username });

    /// <param name="countFor">Friends only: also count the ratings this viewer can see, as on the profile.</param>
    // ponytail: one shared-reviews pass per friend; fine for one server's group, cache if friend lists grow large.
    private List<UserCardDto> Cards(List<FriendEntry> entries, User? countFor = null) => entries
        .Select(e => (User: _userManager.GetUserById(e.UserId), e.Since))
        .Where(x => x.User != null)
        .Select(x => new UserCardDto(
            x.User!.Id, x.User.Username, ImageTag(x.User), x.Since, countFor == null ? null : SharedReviews(x.User, countFor).Count))
        .ToList();

    private UserStateDto State(User u, Relation relation) =>
        new(u.Id, u.Username, ImageTag(u), relation.ToString().ToLowerInvariant());

    private string? ImageTag(User u) =>
        u.ProfileImage is { } image ? _imageProcessor.GetImageCacheTag(image.Path, image.LastModified) : null;

    private User? CurrentUser()
    {
        var claim = User.FindFirst("Jellyfin-UserId")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(claim, out var id) ? _userManager.GetUserById(id) : null;
    }
}

public sealed record UserCardDto(Guid UserId, string Name, string? PrimaryImageTag, DateTime Since, int? RatingCount = null);

public sealed record FriendsDto(IReadOnlyList<UserCardDto> Friends, IReadOnlyList<UserCardDto> Received, IReadOnlyList<UserCardDto> Sent);

/// <summary>State: none, friend, sent (also a request declined quietly), received.</summary>
public sealed record UserStateDto(Guid UserId, string Name, string? PrimaryImageTag, string State);

public sealed record ProfileDto(Guid UserId, string Name, string? PrimaryImageTag, int RatingCount, DateTime? FriendsSince);

public sealed class ItemIdsInput
{
    public List<Guid>? ItemIds { get; set; }
}

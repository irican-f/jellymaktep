// Ported in part from Moonbase (Moonfin-Client/Plugin, Jellyfin/backend/Api/NotificationsController.cs
// and Api/MoonfinMessagesController.cs, plus the Broadcast action of Api/MoonfinController.cs), GPL-3.0.
// Push registration, test push, templates and the Seerr webhook are not ported.
using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace JellyMaktep.Notifications;

/// <summary>The caller's notification feed, read state and preferences; sending; admin messages.</summary>
[ApiController]
[Route("JellyMaktep")]
[Produces(MediaTypeNames.Application.Json)]
[Authorize]
public sealed partial class NotificationsController : ControllerBase
{
    private const int MaxLimit = 100;

    private readonly NotificationStore _store;
    private readonly NotificationCenter _center;
    private readonly IUserManager _userManager;
    private readonly ILibraryManager _libraryManager;

    public NotificationsController(NotificationStore store, NotificationCenter center, IUserManager userManager, ILibraryManager libraryManager)
    {
        _store = store;
        _center = center;
        _userManager = userManager;
        _libraryManager = libraryManager;
    }

    /// <summary>My feed, newest first: my notifications and the server messages active for me.</summary>
    [HttpGet("Notifications")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<FeedPage> GetFeed([FromQuery] string? after, [FromQuery] string? before, [FromQuery] int limit = 50)
    {
        if (CurrentUser() is not { } user)
        {
            return Unauthorized();
        }

        if (limit is < 1 or > MaxLimit)
        {
            return BadRequest($"limit is 1 to {MaxLimit}.");
        }

        try
        {
            // IsVisibleStandalone also checks library access; a deleted item is null.
            return _store.Feed(user.Id, IsAdmin(user), DateTime.UtcNow, after, before, limit,
                id => _libraryManager.GetItemById(id)?.IsVisibleStandalone(user) == true);
        }
        catch (FormatException e)
        {
            return BadRequest(e.Message);
        }
    }

    /// <summary>Marks my notifications or messages read, by id or all.</summary>
    [HttpPost("Notifications/Read")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<UnreadResult> MarkRead([FromBody, Required] ReadInput input)
    {
        if (CurrentUser() is not { } user)
        {
            return Unauthorized();
        }

        return new UnreadResult(_store.MarkRead(user.Id, IsAdmin(user), input.Ids ?? [], input.All, DateTime.UtcNow));
    }

    [HttpGet("Notifications/Prefs")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<NotificationPrefs> GetPrefs() =>
        CurrentUser() is { } user ? new NotificationPrefs { NewMedia = _store.GetNewMedia(user.Id) } : Unauthorized();

    [HttpPut("Notifications/Prefs")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<NotificationPrefs> PutPrefs([FromBody, Required] NotificationPrefs prefs)
    {
        if (CurrentUser() is not { } user)
        {
            return Unauthorized();
        }

        _store.SetNewMedia(user.Id, prefs.NewMedia);
        return new NotificationPrefs { NewMedia = _store.GetNewMedia(user.Id) };
    }

    /// <summary>Sends one notification to a user. Admins and API keys only: this is what JellyBot calls.</summary>
    [HttpPost("Notifications/{userId:guid}")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<SendResult> Send([FromRoute, Required] Guid userId, [FromBody, Required] SendInput input)
    {
        if (input.Validate() is { } error)
        {
            return BadRequest(error);
        }

        if (_userManager.GetUserById(userId) == null)
        {
            return NotFound("No such user.");
        }

        var sent = _center.Send(userId, new Notification
        {
            Type = input.Type,
            ItemId = input.ItemId,
            SeriesId = input.SeriesId,
            Name = input.Name,
            Kind = input.Kind,
            SeasonNumber = input.SeasonNumber,
            EpisodeNumbers = input.EpisodeNumbers,
            Count = input.Count,
            BookUnits = input.BookUnits,
        });
        return new SendResult(sent);
    }

    /// <summary>Every message, scheduled and expired ones included, for the dashboard.</summary>
    [HttpGet("Admin/Messages")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<MessagesResult> GetMessages()
    {
        var messages = _store.Messages();
        foreach (var m in messages.Where(m => m.ItemId != null))
        {
            m.ItemName = _libraryManager.GetItemById(m.ItemId!.Value)?.Name;
        }

        return new MessagesResult(messages);
    }

    /// <summary>Creates a message, or replaces the one with the same Id.</summary>
    [HttpPost("Admin/Messages")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<ServerMessage> SaveMessage([FromBody, Required] ServerMessage message)
    {
        var saved = _store.SaveMessage(message, CurrentUser()?.Id, DateTime.UtcNow);
        if (saved == null)
        {
            return BadRequest("A title or a body is required.");
        }

        _center.MessageChanged(saved);
        return saved;
    }

    /// <summary>Reorders messages; ids left out keep their place after the given ones.</summary>
    [HttpPost("Admin/Messages/Order")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult ReorderMessages([FromBody, Required] OrderInput input)
    {
        _store.ReorderMessages(input.Ids ?? []);
        return NoContent();
    }

    [HttpDelete("Admin/Messages/{messageId}")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult DeleteMessage([FromRoute] string messageId) =>
        _store.DeleteMessage(messageId) ? NoContent() : NotFound();

    /// <summary>Quick message to everyone: a popup message saved like the others.</summary>
    [HttpPost("Admin/Broadcast")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<ServerMessage> Broadcast([FromBody, Required] BroadcastInput input) =>
        SaveMessage(new ServerMessage { Body = input.Message ?? string.Empty, Delivery = ServerMessage.DeliveryPopup });

    private static bool IsAdmin(User user) => user.HasPermission(PermissionKind.IsAdministrator);

    private User? CurrentUser()
    {
        var claim = User.FindFirst("Jellyfin-UserId")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(claim, out var id) ? _userManager.GetUserById(id) : null;
    }
}

public sealed class NotificationPrefs
{
    /// <summary>"New in the library" notifications. Off by default.</summary>
    public bool NewMedia { get; set; }
}

public sealed class ReadInput
{
    public List<string>? Ids { get; set; }

    public bool All { get; set; }
}

public sealed partial class SendInput
{
    public string Type { get; set; } = string.Empty;

    public Guid? ItemId { get; set; }

    public Guid? SeriesId { get; set; }

    public string? Name { get; set; }

    public string? Kind { get; set; }

    public int? SeasonNumber { get; set; }

    public List<int>? EpisodeNumbers { get; set; }

    public int? Count { get; set; }

    public List<string>? BookUnits { get; set; }

    /// <summary>Null when fine, else what is wrong.</summary>
    public string? Validate() =>
        Type is not { Length: <= 64 } || !TypePattern().IsMatch(Type) || Type == NotificationTypes.Message ? "Type is a dotted lower-case name such as jellybot.ready (not message)."
        : Name?.Length > 200 ? "Name is at most 200 characters."
        : Kind?.Length > 32 ? "Kind is at most 32 characters."
        : EpisodeNumbers?.Count > 500 ? "EpisodeNumbers has at most 500 numbers."
        : BookUnits?.Count > 500 || BookUnits?.Any(u => u is not { Length: > 0 and <= 32 }) == true ? "BookUnits has at most 500 labels of 1 to 32 characters."
        : null;

    [GeneratedRegex("^[a-z0-9]+(\\.[a-z0-9]+)*$")]
    private static partial Regex TypePattern();
}

public sealed class OrderInput
{
    public List<string>? Ids { get; set; }
}

public sealed class BroadcastInput
{
    public string? Message { get; set; }
}

public sealed record UnreadResult(int UnreadCount);

/// <summary>Sent is false when the notification was dropped because a "ready" one for the same title is there.</summary>
public sealed record SendResult(bool Sent);

public sealed record MessagesResult(IReadOnlyList<ServerMessage> Items);

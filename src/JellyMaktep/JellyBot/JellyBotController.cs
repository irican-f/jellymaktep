using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using System.Security.Claims;
using JellyMaktep.Notifications;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace JellyMaktep.JellyBot;

/// <summary>JellyBot's address and access token, for signed-in users only: the app bundles neither.</summary>
[ApiController]
[Route("JellyMaktep")]
[Produces(MediaTypeNames.Application.Json)]
[Authorize]
public sealed class JellyBotController : ControllerBase
{
    private readonly JellyBotStore _store;
    private readonly IUserManager _userManager;
    private readonly NotificationCenter _center;

    public JellyBotController(JellyBotStore store, IUserManager userManager, NotificationCenter center)
    {
        _store = store;
        _userManager = userManager;
        _center = center;
    }

    /// <summary>What the app needs to talk to JellyBot; only <c>Configured: false</c> when it is not set.</summary>
    [HttpGet("JellyBot")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<JellyBotConnection> Get()
    {
        if (!IsUser())
        {
            return Unauthorized();
        }

        Response.Headers.CacheControl = "no-store";
        var settings = _store.Load();
        return new JellyBotConnection
        {
            Configured = settings.Url != null,
            Url = settings.Url,
            AccessTokenId = settings.AccessTokenId,
            AccessToken = settings.AccessToken,
        };
    }

    /// <summary>The settings for the dashboard, which never shows a token.</summary>
    [HttpGet("Admin/JellyBot")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<JellyBotAdminView> GetSettings()
    {
        Response.Headers.CacheControl = "no-store";
        var settings = _store.Load();
        return new JellyBotAdminView { Url = settings.Url, HasTokens = settings.AccessToken != null };
    }

    /// <summary>Saves the settings and tells the open apps: a token left out is kept, an empty one is cleared.</summary>
    [HttpPut("Admin/JellyBot")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult PutSettings([FromBody, Required] JellyBotSettings input)
    {
        if (_store.Save(input) is { } refusal)
        {
            return BadRequest(refusal);
        }

        _center.JellyBotChanged();
        return NoContent();
    }

    // An API key passes [Authorize] without being anyone.
    private bool IsUser()
    {
        var claim = User.FindFirst("Jellyfin-UserId")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(claim, out var id) && id != Guid.Empty && _userManager.GetUserById(id) != null;
    }
}

public sealed class JellyBotConnection
{
    public bool Configured { get; set; }

    public string? Url { get; set; }

    public string? AccessTokenId { get; set; }

    public string? AccessToken { get; set; }
}

public sealed class JellyBotAdminView
{
    public string? Url { get; set; }

    public bool HasTokens { get; set; }
}

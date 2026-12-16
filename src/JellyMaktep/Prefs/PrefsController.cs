using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using System.Security.Claims;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace JellyMaktep.Prefs;

/// <summary>The caller's own preferences that follow them across devices.</summary>
[ApiController]
[Route("JellyMaktep/Prefs")]
[Produces(MediaTypeNames.Application.Json)]
[Authorize]
public sealed class PrefsController : ControllerBase
{
    private readonly PrefsStore _store;
    private readonly IUserManager _userManager;

    public PrefsController(PrefsStore store, IUserManager userManager)
    {
        _store = store;
        _userManager = userManager;
    }

    /// <summary>Series whose filler and recap episodes I hide.</summary>
    [HttpGet("HideFiller")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<HideFiller> GetHideFiller() =>
        CurrentUserId() is { } id ? new HideFiller { SeriesIds = _store.Load(id).HideFillerSeries } : Unauthorized();

    /// <summary>Replaces my list.</summary>
    [HttpPut("HideFiller")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult PutHideFiller([FromBody, Required] HideFiller input)
    {
        if (CurrentUserId() is not { } id)
        {
            return Unauthorized();
        }

        if (input.SeriesIds?.Count > PrefsStore.MaxSeries)
        {
            return BadRequest($"At most {PrefsStore.MaxSeries} series.");
        }

        _store.SetHideFiller(id, input.SeriesIds ?? []);
        return NoContent();
    }

    private Guid? CurrentUserId()
    {
        var claim = User.FindFirst("Jellyfin-UserId")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(claim, out var id) && _userManager.GetUserById(id) != null ? id : null;
    }
}

public sealed class HideFiller
{
    public List<Guid>? SeriesIds { get; set; }
}

public sealed class UserPrefs
{
    public List<Guid> HideFillerSeries { get; set; } = new();
}

/// <summary>One prefs file per user.</summary>
public sealed class PrefsStore(string folder)
{
    public const int MaxSeries = 5000;

    // ponytail: one global lock; per-user locks if contention ever shows up.
    private readonly Lock _gate = new();

    public UserPrefs Load(Guid userId)
    {
        lock (_gate)
        {
            return JsonFile.Read<UserPrefs>(PathFor(userId)) ?? new();
        }
    }

    public void SetHideFiller(Guid userId, IEnumerable<Guid> seriesIds)
    {
        lock (_gate)
        {
            var prefs = JsonFile.Read<UserPrefs>(PathFor(userId)) ?? new();
            prefs.HideFillerSeries = seriesIds.Where(id => id != Guid.Empty).Distinct().ToList();
            JsonFile.Write(PathFor(userId), prefs);
        }
    }

    private string PathFor(Guid userId) => Path.Combine(folder, userId.ToString("N") + ".json");
}

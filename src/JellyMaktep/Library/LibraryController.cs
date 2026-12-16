using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using System.Security.Claims;
using JellyMaktep.Reviews;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace JellyMaktep.Library;

/// <summary>Which titles of an outside list are on the server for the caller.</summary>
[ApiController]
[Route("JellyMaktep/Library")]
[Produces(MediaTypeNames.Application.Json)]
[Authorize]
public sealed class LibraryController : ControllerBase
{
    public const int MaxItems = 1000;

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;

    public LibraryController(ILibraryManager libraryManager, IUserManager userManager)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
    }

    /// <summary>For each title (TMDB, IMDb or TVDB id), the caller's movie or series, in the same order.</summary>
    [HttpPost("Lookup")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<LookupResult> Lookup([FromBody, Required] LookupInput input)
    {
        var claim = User.FindFirst("Jellyfin-UserId")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(claim, out var id) || _userManager.GetUserById(id) is not { } user)
        {
            return Unauthorized();
        }

        var items = input.Items ?? [];
        if (items.Count > MaxItems)
        {
            return BadRequest($"At most {MaxItems} items.");
        }

        return new LookupResult(items.Count == 0 ? [] : LibraryMatch.Match(items, new ItemLookup(_libraryManager, user).All()));
    }
}

public sealed class LookupInput
{
    public List<LookupTitle>? Items { get; set; }
}

/// <summary>A title of an outside list. Type is Movie or Series (TMDB ids repeat across them); null matches both.</summary>
public sealed class LookupTitle
{
    public string? Tmdb { get; set; }

    public string? Imdb { get; set; }

    public string? Tvdb { get; set; }

    public string? Type { get; set; }
}

public sealed record LookupMatch(string? Tmdb, string? Imdb, string? Tvdb, Guid? ItemId);

public sealed record LookupResult(IReadOnlyList<LookupMatch> Items);

public static class LibraryMatch
{
    private static readonly string[] Providers = ["Tmdb", "Imdb", "Tvdb"];

    /// <summary>First by TMDB, then IMDb, then TVDB id, within the title's type.</summary>
    public static List<LookupMatch> Match(IReadOnlyList<LookupTitle> titles, IEnumerable<LibraryItem> library)
    {
        // (type, provider, id) -> item; the first item wins on duplicates.
        var index = new Dictionary<(string, string, string), Guid>();
        foreach (var item in library)
        {
            foreach (var (provider, value) in item.ProviderIds)
            {
                var name = Providers.FirstOrDefault(p => string.Equals(p, provider, StringComparison.OrdinalIgnoreCase));
                if (name != null && !string.IsNullOrWhiteSpace(value))
                {
                    index.TryAdd((item.Type, name, value.Trim().ToLowerInvariant()), item.Id);
                }
            }
        }

        return titles.Select(t =>
        {
            string[] types = t.Type is "Movie" or "Series" ? [t.Type] : ["Movie", "Series"];
            var hit = (from provider in Providers
                       let value = provider switch { "Tmdb" => t.Tmdb, "Imdb" => t.Imdb, _ => t.Tvdb }
                       where !string.IsNullOrWhiteSpace(value)
                       from type in types
                       select index.TryGetValue((type, provider, value.Trim().ToLowerInvariant()), out var id) ? id : (Guid?)null)
                .FirstOrDefault(id => id != null);
            return new LookupMatch(t.Tmdb, t.Imdb, t.Tvdb, hit);
        }).ToList();
    }
}

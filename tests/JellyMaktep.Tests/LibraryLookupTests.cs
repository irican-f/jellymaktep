using JellyMaktep.Library;
using JellyMaktep.Reviews;

namespace JellyMaktep.Tests;

public sealed class LibraryLookupTests
{
    private static readonly LibraryItem Matrix = new(Guid.NewGuid(), "Movie", "The Matrix", new Dictionary<string, string> { ["Tmdb"] = "603", ["Imdb"] = "tt0133093" });
    private static readonly LibraryItem Office = new(Guid.NewGuid(), "Series", "The Office", new Dictionary<string, string> { ["tvdb"] = "73244", ["Tmdb"] = "2316" });
    private static readonly LibraryItem Lost = new(Guid.NewGuid(), "Series", "Lost", new Dictionary<string, string> { ["Tmdb"] = "603" });

    [Fact]
    public void Matches_by_any_provider_id_in_input_order()
    {
        var result = LibraryMatch.Match(
            [
                new LookupTitle { Tvdb = "73244", Type = "Series" },
                new LookupTitle { Tmdb = "999", Type = "Movie" },
                new LookupTitle { Imdb = "TT0133093" },
                new LookupTitle { Tmdb = "999", Imdb = "tt0133093", Type = "Movie" },
            ],
            [Matrix, Office]);

        Assert.Equal([Office.Id, null, Matrix.Id, Matrix.Id], result.Select(r => r.ItemId));
        Assert.Equal("999", result[1].Tmdb);
    }

    [Fact]
    public void Tmdb_id_matches_only_within_the_type()
    {
        var result = LibraryMatch.Match(
            [new LookupTitle { Tmdb = "603", Type = "Series" }, new LookupTitle { Tmdb = "603", Type = "Movie" }, new LookupTitle { Tmdb = "2316", Type = "Movie" }],
            [Matrix, Lost, Office]);

        Assert.Equal([Lost.Id, Matrix.Id, null], result.Select(r => r.ItemId));
    }

    // The library passed in is already the caller's (ItemLookup.All queries with the user's access).
    [Fact]
    public void Titles_outside_the_callers_library_are_absent()
    {
        var result = LibraryMatch.Match([new LookupTitle { Tmdb = "603", Type = "Movie" }], []);
        Assert.Null(Assert.Single(result).ItemId);
    }
}

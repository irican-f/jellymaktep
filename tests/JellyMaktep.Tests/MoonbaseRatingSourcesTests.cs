using System.Net;
using System.Text.Json.Nodes;
using JellyMaktep.Moonbase;

namespace JellyMaktep.Tests;

// Ported from JellyBot's MoonbaseRatingSourcesJobTests.
public sealed class MoonbaseRatingSourcesTests
{
    private static bool NeedsWriting(string? settingsJson) =>
        MoonbaseRatingSources.NeedsWriting(MoonbaseRatingSources.ReadRatingSources(settingsJson is null ? null : JsonNode.Parse(settingsJson)));

    [Fact]
    public void Needs_writing_when_user_has_no_settings() => Assert.True(NeedsWriting(null));

    [Fact]
    public void Needs_writing_when_global_profile_has_no_source_list() =>
        Assert.True(NeedsWriting("""{"schemaVersion":2,"global":{"mdblistEnabled":true}}"""));

    [Fact]
    public void Needs_writing_when_list_lacks_myanimelist() =>
        Assert.True(NeedsWriting("""{"global":{"mdblistRatingSources":["imdb","tomatoes"]}}"""));

    [Fact]
    public void No_writing_when_list_has_myanimelist() =>
        Assert.False(NeedsWriting("""{"global":{"mdblistRatingSources":["imdb","myanimelist"]}}"""));

    [Fact]
    public void No_writing_when_myanimelist_has_different_casing() =>
        Assert.False(NeedsWriting("""{"global":{"mdblistRatingSources":["IMDb","MyAnimeList"]}}"""));

    [Fact]
    public void Classifies_moonbase_answers()
    {
        Assert.Equal(MoonbaseRatingSources.Answer.NoSettings, MoonbaseRatingSources.Classify(HttpStatusCode.NotFound, "{\"error\":\"No settings found for user\"}"));
        Assert.Equal(MoonbaseRatingSources.Answer.NotInstalled, MoonbaseRatingSources.Classify(HttpStatusCode.NotFound, string.Empty));
        Assert.Equal(MoonbaseRatingSources.Answer.SyncOff, MoonbaseRatingSources.Classify(HttpStatusCode.ServiceUnavailable, "off"));
        Assert.Equal(MoonbaseRatingSources.Answer.Settings, MoonbaseRatingSources.Classify(HttpStatusCode.OK, "{}"));
        Assert.Throws<HttpRequestException>(() => MoonbaseRatingSources.Classify(HttpStatusCode.Unauthorized, string.Empty));
    }
}

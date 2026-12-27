using System.Text.Json;

namespace DualSenseHub.ModSearch.Tests;

public sealed class NexusModsSearchRequestBuilderTests
{
    [Fact]
    public void BuildSearchQueries_WithoutKeywordsReturnsBoundedBaseQueries()
    {
        var queries = NexusModsSearchRequestBuilder.BuildSearchQueries(null);

        Assert.Equal(9, queries.Count);
        Assert.True(queries.Count <= NexusModsSearchRequestBuilder.MaxSearchQueries);
        Assert.Equal(queries.Count, queries.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(
            new[]
            {
                "dual sense",
                "ps5",
                "ps4",
                "playstation",
                "ps icons",
                "adaptive trigger",
                "haptic",
                "controller speaker",
                "gyro"
            },
            queries);
        Assert.DoesNotContain("dualsense", queries);
        Assert.DoesNotContain("gyroscope", queries);
        Assert.All(queries, query => Assert.True(
            NexusModsSearchRequestBuilder.NormalizeSearchQuery(query).Length >= 2));
    }

    [Fact]
    public void BuildSearchQueries_IncludesNormalizedKeywordsAndDeduplicates()
    {
        var queries = NexusModsSearchRequestBuilder.BuildSearchQueries(
            ["  HUD  ", "ps5", "Power-Shell", "x", "\"", "hud", "adaptive triggers", "controller speaker"]);

        Assert.Equal(NexusModsSearchRequestBuilder.BaseSearchQueries.Count + 3, queries.Count);
        Assert.Equal("hud", queries[9]);
        Assert.Equal("power shell", queries[10]);
        Assert.Equal("adaptive triggers", queries[11]);
        Assert.Equal(queries.Count, queries.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void BuildSearchQueries_CapsTotalQueriesIncludingKeywords()
    {
        var keywords = Enumerable.Range(1, 12).Select(index => $"keyword{index}").ToArray();

        var queries = NexusModsSearchRequestBuilder.BuildSearchQueries(keywords);

        Assert.Equal(NexusModsSearchRequestBuilder.MaxSearchQueries, queries.Count);
        Assert.Equal("keyword1", queries[9]);
        Assert.Equal("keyword8", queries[16]);
        Assert.DoesNotContain("keyword9", queries);
    }

    [Theory]
    [InlineData("The Witcher® 3: Wild Hunt", "The Witcher 3: Wild Hunt")]
    [InlineData("DARK SOULS™ III", "DARK SOULS III")]
    [InlineData("Marvel’s Spider-Man", "Marvel's Spider-Man")]
    [InlineData("Assassin‘s Creed© II™", "Assassin's Creed II")]
    [InlineData("  Game℠   Name  ", "Game Name")]
    [InlineData("Baldurʼs Gate 3＇", "Baldur's Gate 3'")]
    public void NormalizeGameNameForLookup_RemovesNeutralMarksAndNormalizesApostrophes(
        string input,
        string expected)
    {
        Assert.Equal(expected, NexusModsSearchRequestBuilder.NormalizeGameNameForLookup(input));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("A", false)]
    [InlineData("®", false)]
    [InlineData("AB", true)]
    [InlineData("Hades", true)]
    public void IsUsableGameLookupName_RequiresAtLeastTwoSignificantCharacters(string? input, bool expected)
    {
        Assert.Equal(expected, NexusModsSearchRequestBuilder.IsUsableGameLookupName(input));
    }

    [Fact]
    public void BuildGameLookupBody_NormalizesVariablesAndUsesDeterministicSortedLookup()
    {
        var body = NexusModsSearchRequestBuilder.BuildGameLookupBody("Marvel’s Spider-Man");

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.Equal("Marvel's Spider-Man", root.GetProperty("variables").GetProperty("name").GetString());
        var query = root.GetProperty("query").GetString();
        Assert.NotNull(query);
        Assert.Contains("games(filter:", query, StringComparison.Ordinal);
        Assert.Contains("op: WILDCARD", query, StringComparison.Ordinal);
        Assert.Contains("sort: [{ name: { direction: ASC } }]", query, StringComparison.Ordinal);
        Assert.Contains("count: 50", query, StringComparison.Ordinal);
        Assert.Contains("nodes { name domainName }", query, StringComparison.Ordinal);
        Assert.DoesNotContain("®", query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("®")]
    [InlineData("   ")]
    public void BuildGameLookupBody_RejectsUnusableNames(string gameName)
    {
        Assert.ThrowsAny<ArgumentException>(() => NexusModsSearchRequestBuilder.BuildGameLookupBody(gameName));
    }

    [Fact]
    public void BuildSearchBody_AlwaysIncludesSingleGameFilterAdultExclusionAndPagination()
    {
        var body = NexusModsSearchRequestBuilder.BuildSearchBody("Power-Shell", 37, ["starfield"]);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.Equal("power shell", root.GetProperty("query").GetString());
        var filters = root.GetProperty("filters");
        Assert.Equal("exclude", filters.GetProperty("adult").GetString());
        Assert.Equal(
            new[] { "starfield" },
            filters.GetProperty("games").EnumerateArray().Select(item => item.GetString()));
        var pagination = root.GetProperty("pagination");
        Assert.Equal("page", pagination.GetProperty("type").GetString());
        Assert.Equal(1, pagination.GetProperty("page").GetInt32());
        Assert.Equal(37, pagination.GetProperty("page_size").GetInt32());
    }

    [Fact]
    public void BuildSearchBody_RejectsMissingMultipleOrInvalidGameDomains()
    {
        Assert.Throws<ArgumentException>(() =>
            NexusModsSearchRequestBuilder.BuildSearchBody("ps5", 10, null));
        Assert.Throws<ArgumentException>(() =>
            NexusModsSearchRequestBuilder.BuildSearchBody("ps5", 10, []));
        Assert.Throws<ArgumentException>(() =>
            NexusModsSearchRequestBuilder.BuildSearchBody("ps5", 10, ["starfield", "hades"]));
        Assert.Throws<ArgumentException>(() =>
            NexusModsSearchRequestBuilder.BuildSearchBody("ps5", 10, ["Starfield"]));
        Assert.Throws<ArgumentException>(() =>
            NexusModsSearchRequestBuilder.BuildSearchBody("ps5", 10, ["../evil"]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("\"\"")]
    public void BuildSearchBody_RejectsUnusableQueries(string query)
    {
        Assert.Throws<ArgumentException>(() =>
            NexusModsSearchRequestBuilder.BuildSearchBody(query, 10, ["starfield"]));
    }

    [Fact]
    public void BuildSearchBody_EnforcesNormalizedSearchQueryLengthLimit()
    {
        var maxLengthQuery = new string('a', NexusModsSearchRequestBuilder.MaxSearchQueryLength);
        var tooLongQuery = new string('a', NexusModsSearchRequestBuilder.MaxSearchQueryLength + 1);

        var body = NexusModsSearchRequestBuilder.BuildSearchBody(maxLengthQuery, 10, ["starfield"]);

        using (var document = JsonDocument.Parse(body))
        {
            Assert.Equal(maxLengthQuery, document.RootElement.GetProperty("query").GetString());
        }

        Assert.Throws<ArgumentException>(() =>
            NexusModsSearchRequestBuilder.BuildSearchBody(tooLongQuery, 10, ["starfield"]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    public void BuildSearchBody_RejectsInvalidPageSize(int pageSize)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            NexusModsSearchRequestBuilder.BuildSearchBody("ps5", pageSize, ["starfield"]));
    }
}

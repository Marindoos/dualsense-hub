using DualSenseHub.Core.Models;

namespace DualSenseHub.ModSearch.Tests;

public sealed class ModSearchRequestTests
{
    [Fact]
    public void Constructor_NormalizesIdentityKeywordsAndDefaultLimit()
    {
        var request = new ModSearchRequest(
            "  Hades  ",
            1145360,
            [" roguelike ", null!, "ROGUELIKE", "Hades", "  "]);

        Assert.Equal("Hades", request.GameName);
        Assert.Equal(1145360, request.SteamAppId);
        Assert.Equal(new[] { "roguelike", "Hades" }, request.Keywords);
        Assert.Equal(30, request.MaxResultsPerSource);
        Assert.Equal(ModSearchRequest.DefaultMaxResultsPerSource, request.MaxResultsPerSource);
    }

    [Fact]
    public void Constructor_AllowsWhitespaceGameNameWhenAppIdIsProvided()
    {
        var request = new ModSearchRequest("   ", 42, maxResultsPerSource: 100);

        Assert.Null(request.GameName);
        Assert.Equal(42, request.SteamAppId);
        Assert.Empty(request.Keywords);
        Assert.Equal(100, request.MaxResultsPerSource);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_RequiresGameNameOrAppId(string? gameName)
    {
        Assert.Throws<ArgumentException>(() => new ModSearchRequest(gameName, null));
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"  \"")]
    public void Constructor_RejectsGameNameWithoutSignificantCharacters(string gameName)
    {
        Assert.Throws<ArgumentException>(() => new ModSearchRequest(gameName, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_RejectsNonPositiveAppId(int appId)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ModSearchRequest(null, appId));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(101)]
    public void Constructor_RejectsInvalidResultsLimit(int maxResultsPerSource)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ModSearchRequest("Hades", null, maxResultsPerSource: maxResultsPerSource));
    }

    [Fact]
    public void Constructor_RejectsTooLongOrControlCharacterGameName()
    {
        Assert.Throws<ArgumentException>(() => new ModSearchRequest(
            new string('a', ModSearchRequest.MaxGameNameLength + 1),
            null));
        Assert.Throws<ArgumentException>(() => new ModSearchRequest("Hades\u0001", null));
    }

    [Fact]
    public void Constructor_RejectsInvalidKeywords()
    {
        Assert.Throws<ArgumentException>(() => new ModSearchRequest(
            "Hades",
            null,
            [new string('k', ModSearchRequest.MaxKeywordLength + 1)]));
        Assert.Throws<ArgumentException>(() => new ModSearchRequest(
            "Hades",
            null,
            ["bad\u0001word"]));
        Assert.Throws<ArgumentException>(() => new ModSearchRequest(
            "Hades",
            null,
            Enumerable.Range(1, ModSearchRequest.MaxKeywords + 1)
                .Select(index => $"term-{index}")
                .ToArray()));
    }
}

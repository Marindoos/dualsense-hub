using DualSenseHub.Core.Validation;

namespace DualSenseHub.ModSearch.Tests;

public sealed class ModSearchTextTests
{
    [Fact]
    public void MatchesPhrase_RequiresCompleteTokens()
    {
        Assert.False(ModSearchText.MatchesPhrase(["gyroid"], ["gyro"]));
        Assert.True(ModSearchText.MatchesPhrase(["gyro"], ["gyro"]));
    }

    [Fact]
    public void GetGameNamePhrases_RequiresFullNameAndAllowsOmittingOnlyLeadingArticle()
    {
        var takesTwo = ModSearchText.GetGameNamePhrases("It Takes Two");
        Assert.Equal(new[] { "it", "takes", "two" }, Assert.Single(takesTwo));

        var witcher = ModSearchText.GetGameNamePhrases("The Witcher 3");
        Assert.Equal(2, witcher.Length);
        Assert.Equal(new[] { "the", "witcher", "3" }, witcher[0]);
        Assert.Equal(new[] { "witcher", "3" }, witcher[1]);
    }

    [Fact]
    public void CompatibilityUrl_RejectsUserInfoAndControlCharactersButKeepsSpaces()
    {
        Assert.False(CompatibilityUrl.TryValidateHttpUrl("https://github.com@evil.example/x", out _, out _));
        Assert.False(CompatibilityUrl.TryValidateHttpUrl("https://example.com/mods/line\nbreak", out _, out _));
        Assert.False(CompatibilityUrl.TryValidateHttpUrl("https://example.com/mods/line\rbreak", out _, out _));

        Assert.True(CompatibilityUrl.TryValidateHttpUrl(
            "https://example.com/mods/My Mod",
            out var trimmed,
            out var uri));
        Assert.Equal("https://example.com/mods/My Mod", trimmed);
        Assert.NotNull(uri);
    }

    [Fact]
    public void CompatibilityUrl_MatchesTheCatalogImporterRule()
    {
        Assert.True(CompatibilityUrl.TryValidateHttpUrl(
            " https://example.com/mods/My Mod ",
            out var trimmed,
            out _));
        Assert.Equal("https://example.com/mods/My Mod", trimmed);
        Assert.False(CompatibilityUrl.TryValidateHttpUrl("file:///C:/mod.zip", out _, out _));
        Assert.False(CompatibilityUrl.TryValidateHttpUrl(
            "https://example.com/" + new string('a', CompatibilityUrl.MaxLength),
            out _,
            out _));
    }
}

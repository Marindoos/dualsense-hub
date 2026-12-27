namespace DualSenseHub.ModSearch.Tests;

public sealed class NexusModsUrlTests
{
    [Theory]
    [InlineData("https://www.nexusmods.com/starfield/mods/215")]
    [InlineData("https://www.nexusmods.com/cyberpunk2077/mods/1")]
    [InlineData("https://www.nexusmods.com/hades-2/mods/17983028068567")]
    [InlineData(" https://www.nexusmods.com/starfield/mods/215/ ")]
    [InlineData("https://www.nexusmods.com:443/starfield/mods/215")]
    public void TryValidateNexusModUrl_AcceptsOfficialModUrls(string value)
    {
        Assert.True(ModSearchUrl.TryValidateNexusModUrl(value, out var trimmedUrl));
        Assert.Equal(value.Trim(), trimmedUrl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://www.nexusmods.com/starfield/mods/215")]
    [InlineData("https://nexusmods.com/starfield/mods/215")]
    [InlineData("https://api.nexusmods.com/starfield/mods/215")]
    [InlineData("https://www.nexusmods.com.evil.example/starfield/mods/215")]
    [InlineData("https://www.nexusmods.com/")]
    [InlineData("https://www.nexusmods.com/starfield")]
    [InlineData("https://www.nexusmods.com/starfield/mods")]
    [InlineData("https://www.nexusmods.com/starfield/mods/215/files")]
    [InlineData("https://www.nexusmods.com/Starfield/mods/215")]
    [InlineData("https://www.nexusmods.com/starfield/Mods/215")]
    [InlineData("https://www.nexusmods.com/starfield/mods/0")]
    [InlineData("https://www.nexusmods.com/starfield/mods/012")]
    [InlineData("https://www.nexusmods.com/starfield/mods/abc")]
    [InlineData("https://www.nexusmods.com/starfield/mods/215?tab=files")]
    [InlineData("https://www.nexusmods.com/starfield/mods/215#description")]
    [InlineData("https://www.nexusmods.com/starfield/mods/215//")]
    [InlineData("https://www.nexusmods.com/starfield/mods/%32")]
    [InlineData("https://user@www.nexusmods.com/starfield/mods/215")]
    [InlineData("https://www.nexusmods.com/starfield/mods/21\n5")]
    [InlineData("https://www.nexusmods.com/starfield/mods/21 5")]
    [InlineData("https://www.nexusmods.com/starfield/../starfield/mods/215")]
    [InlineData("https://www.nexusmods.com/starfield/mods/../mods/215")]
    [InlineData("https://www.nexusmods.com/starfield/./mods/215")]
    [InlineData("https://www.nexusmods.com\\starfield\\mods\\215")]
    [InlineData("https://www.nexusmods.com/games/starfield/mods/215")]
    public void TryValidateNexusModUrl_RejectsUnsafeOrForeignUrls(string? value)
    {
        Assert.False(ModSearchUrl.TryValidateNexusModUrl(value, out var trimmedUrl));
        Assert.Equal(string.Empty, trimmedUrl);
    }

    [Fact]
    public void TryValidateNexusModUrl_RejectsOverlongUrl()
    {
        var url = "https://www.nexusmods.com/starfield/mods/215?x=" + new string('a', ModSearchUrl.MaxLength);
        Assert.False(ModSearchUrl.TryValidateNexusModUrl(url, out _));
    }

    [Theory]
    [InlineData("starfield")]
    [InlineData("cyberpunk2077")]
    [InlineData("hades-2")]
    [InlineData("a")]
    public void TryValidateNexusGameDomain_AcceptsLowercaseDomain(string value)
    {
        Assert.True(ModSearchUrl.TryValidateNexusGameDomain(value, out var domain));
        Assert.Equal(value, domain);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Starfield")]
    [InlineData("star_field")]
    [InlineData("star field")]
    [InlineData("-starfield")]
    [InlineData("starfield-")]
    [InlineData("../starfield")]
    [InlineData("starfield/mods")]
    [InlineData("starfield?x")]
    [InlineData("starfield\n")]
    public void TryValidateNexusGameDomain_RejectsInvalidDomain(string? value)
    {
        Assert.False(ModSearchUrl.TryValidateNexusGameDomain(value, out var domain));
        Assert.Equal(string.Empty, domain);
    }

    [Fact]
    public void TryValidateNexusGameDomain_RejectsOverlongDomain()
    {
        Assert.False(ModSearchUrl.TryValidateNexusGameDomain(new string('a', 65), out _));
        Assert.True(ModSearchUrl.TryValidateNexusGameDomain(new string('a', 64), out _));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("215")]
    [InlineData("17983028068567")]
    [InlineData("12345678901234567890")]
    public void TryValidateNexusNumericId_AcceptsPositiveDecimalIds(string value)
    {
        Assert.True(ModSearchUrl.TryValidateNexusNumericId(value, out var id));
        Assert.Equal(value, id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("012")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("12a")]
    [InlineData(" 215")]
    [InlineData("215 ")]
    [InlineData("123456789012345678901")]
    public void TryValidateNexusNumericId_RejectsInvalidIds(string? value)
    {
        Assert.False(ModSearchUrl.TryValidateNexusNumericId(value, out var id));
        Assert.Equal(string.Empty, id);
    }

    [Fact]
    public void BuildNexusModUrl_AndCanonicalKey_ProduceStableOfficialUrl()
    {
        var built = ModSearchUrl.BuildNexusModUrl("starfield", "215");
        Assert.Equal("https://www.nexusmods.com/starfield/mods/215", built);
        Assert.True(ModSearchUrl.TryValidateNexusModUrl(built, out _));
        Assert.Equal(
            ModSearchUrl.CanonicalKey(built),
            ModSearchUrl.CanonicalKey("https://WWW.NEXUSMODS.COM/starfield/mods/215/"));
    }
}

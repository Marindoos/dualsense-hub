using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Tests;

public sealed class CompatibilityModelTests
{
    [Fact]
    public void SolutionKind_DistinguishesNativeModificationAndEmulation()
    {
        Assert.Equal(CompatibilitySolutionKind.Native, CreateEntry(CompatibilityCategory.Native).SolutionKind);
        Assert.Equal(CompatibilitySolutionKind.Modification, CreateEntry(CompatibilityCategory.NativeMod).SolutionKind);
        Assert.Equal(CompatibilitySolutionKind.Modification, CreateEntry(CompatibilityCategory.IconMod).SolutionKind);
        Assert.Equal(CompatibilitySolutionKind.Emulation, CreateEntry(CompatibilityCategory.SteamInput).SolutionKind);
        Assert.Equal(CompatibilitySolutionKind.Emulation, CreateEntry(CompatibilityCategory.Ds4Windows).SolutionKind);
    }

    [Fact]
    public void GetFeatureValue_KeepsUnknownDistinctFromFalse()
    {
        var entry = CreateEntry(CompatibilityCategory.NativeMod);
        entry.Features.Add(new CompatibilityFeature
        {
            Feature = DualSenseFeature.AdaptiveTriggers,
            Value = null
        });
        entry.Features.Add(new CompatibilityFeature
        {
            Feature = DualSenseFeature.HapticFeedback,
            Value = false
        });

        Assert.Null(entry.GetFeatureValue(DualSenseFeature.AdaptiveTriggers));
        Assert.False(entry.GetFeatureValue(DualSenseFeature.HapticFeedback));
        Assert.Equal(9, Enum.GetValues<CompatibilityCategory>().Length);
        Assert.Equal(4, Enum.GetValues<CompatibilitySupportStatus>().Length);
        Assert.Equal(3, Enum.GetValues<CompatibilityTrustStatus>().Length);
    }

    private static CompatibilityEntry CreateEntry(CompatibilityCategory category) => new()
    {
        SteamAppId = 1,
        GameName = "Test Game",
        Category = category,
        SupportStatus = CompatibilitySupportStatus.Unknown,
        TrustStatus = CompatibilityTrustStatus.Unverified
    };
}

namespace DualSenseHub.Core.Models;

public enum CompatibilityCategory
{
    Native,
    NativeMod,
    IconMod,
    AdaptiveTriggers,
    HapticFeedback,
    ControllerSpeaker,
    Gyroscope,
    SteamInput,
    Ds4Windows
}

public enum CompatibilitySupportStatus
{
    FullySupported,
    PartiallySupported,
    NotSupported,
    Unknown
}

public enum CompatibilityTrustStatus
{
    Verified,
    Known,
    Unverified
}

public enum DualSenseFeature
{
    PlayStationIcons,
    AdaptiveTriggers,
    HapticFeedback,
    ControllerSpeaker,
    Gyroscope
}

public enum CompatibilitySolutionKind
{
    Native,
    Modification,
    Emulation
}

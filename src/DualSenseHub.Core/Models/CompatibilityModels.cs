namespace DualSenseHub.Core.Models;

public sealed class CompatibilityEntry
{
    public int Id { get; set; }
    public int SteamAppId { get; set; }
    public required string GameName { get; set; }
    public CompatibilityCategory Category { get; set; }
    public CompatibilitySupportStatus SupportStatus { get; set; }
    public CompatibilityTrustStatus TrustStatus { get; set; }
    public string? Limitations { get; set; }
    public List<CompatibilityFeature> Features { get; set; } = [];
    public List<SourceEvidence> Sources { get; set; } = [];
    public List<Mod> Mods { get; set; } = [];

    public CompatibilitySolutionKind SolutionKind => Category switch
    {
        CompatibilityCategory.Native => CompatibilitySolutionKind.Native,
        CompatibilityCategory.SteamInput or CompatibilityCategory.Ds4Windows => CompatibilitySolutionKind.Emulation,
        _ => CompatibilitySolutionKind.Modification
    };

    public bool? GetFeatureValue(DualSenseFeature feature)
    {
        return Features.FirstOrDefault(item => item.Feature == feature)?.Value;
    }
}

public sealed class CompatibilityFeature
{
    public int Id { get; set; }
    public int CompatibilityEntryId { get; set; }
    public DualSenseFeature Feature { get; set; }
    public bool? Value { get; set; }
}

public sealed class SourceEvidence
{
    public int Id { get; set; }
    public int CompatibilityEntryId { get; set; }
    public required string Source { get; set; }
    public string? Url { get; set; }
    public string? Identifier { get; set; }
    public DateTimeOffset? RetrievedAt { get; set; }
}

public sealed class Mod
{
    public required string Id { get; set; }
    public int CompatibilityEntryId { get; set; }
    public int SteamAppId { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public CompatibilityCategory Category { get; set; }
    public required string SourceUrl { get; set; }
    public string? DownloadUrl { get; set; }
    public required string Version { get; set; }
    public string? SupportedGameVersions { get; set; }
    public string? Author { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public CompatibilityTrustStatus TrustStatus { get; set; }
    public string? InstallInstructions { get; set; }
    public string? UninstallInstructions { get; set; }
    public string? Limitations { get; set; }
    public string? KnownConflicts { get; set; }
    public string? ExpectedSha256 { get; set; }
    public List<ModFeature> Features { get; set; } = [];
    public List<ModVersion> Versions { get; set; } = [];
    public List<ModInstallScenario> InstallScenarios { get; set; } = [];

    public bool? GetFeatureValue(DualSenseFeature feature)
    {
        return Features.FirstOrDefault(item => item.Feature == feature)?.Value;
    }
}

public sealed class ModFeature
{
    public int Id { get; set; }
    public required string ModId { get; set; }
    public DualSenseFeature Feature { get; set; }
    public bool? Value { get; set; }
}

public sealed class ModVersion
{
    public int Id { get; set; }
    public required string ModId { get; set; }
    public required string Version { get; set; }
    public string? DownloadUrl { get; set; }
    public string? SupportedGameVersions { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public string? ExpectedSha256 { get; set; }
}

/// <summary>
/// Raw validated install scenario stored in the local catalog and bound to the exact mod id and version.
/// <see cref="ScenarioJson"/> is revalidated whenever it is loaded and is never used as executable code.
/// </summary>
public sealed class ModInstallScenario
{
    public required string ModId { get; set; }
    public required string ModVersion { get; set; }
    public required string ScenarioId { get; set; }
    public required string ScenarioJson { get; set; }
}

public sealed class CatalogVersion
{
    public int Id { get; set; }
    public required string DatabaseVersion { get; set; }
    public int SchemaVersion { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? FreshnessWatermark { get; set; }
    public DateTimeOffset ImportedAt { get; set; }
    public required string ContentHash { get; set; }
    public required string PayloadJson { get; set; }
    public bool IsCurrent { get; set; }

    /// <summary>
    /// Version that was active immediately before this version was imported or reactivated.
    /// Rollback follows this activation-history link instead of catalog ids.
    /// </summary>
    public int? PreviousVersionId { get; set; }
}

public sealed record CompatibilityCatalogState(
    int SchemaVersion,
    string? CatalogVersion,
    DateTimeOffset? UpdatedAt,
    int EntryCount);

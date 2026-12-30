using DualSenseHub.Core.Models;

namespace DualSenseHub.ModInstaller;

/// <summary>
/// Options for safe scenario-file extraction into a temporary staging directory.
/// The extraction size limit may be lowered (for example in tests or restrictive configurations)
/// but cannot exceed <see cref="ModArchiveContract.MaxStagedExtractionBytes"/>.
/// </summary>
public sealed class ModArchiveStagingOptions
{
    public string TemporaryRoot { get; init; } =
        Path.Combine(Path.GetTempPath(), "DualSenseHub", "ModInstaller");

    public long MaxExtractedBytes { get; init; } = ModArchiveContract.MaxStagedExtractionBytes;
}

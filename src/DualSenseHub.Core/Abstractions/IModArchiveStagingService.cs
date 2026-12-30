using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Abstractions;

/// <summary>
/// Safely validates archive entry paths and extracts only the files referenced by the controlled
/// install scenario from a successful download result into a unique temporary staging directory.
/// It never reads a scenario from the archive, never modifies game files, never creates backups,
/// and never executes scenario actions.
/// </summary>
public interface IModArchiveStagingService
{
    Task<ModArchiveStagingResult> StageAsync(
        ModArchiveDownloadResult downloadResult,
        CancellationToken cancellationToken = default);
}

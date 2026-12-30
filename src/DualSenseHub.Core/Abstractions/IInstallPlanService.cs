using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Abstractions;

/// <summary>
/// Builds a read-only, user-facing installation plan from a selected game, exact mod metadata,
/// verified scenario/download result, and staged archive files. It checks the game, version,
/// staged-file mapping, and target path conflicts without modifying game files, creating backups,
/// or executing scenario actions.
/// </summary>
public interface IInstallPlanService
{
    Task<InstallPlanResult> BuildPlanAsync(
        InstallPlanRequest request,
        CancellationToken cancellationToken = default);
}

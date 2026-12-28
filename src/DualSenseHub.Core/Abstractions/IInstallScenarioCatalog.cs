using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Abstractions;

/// <summary>
/// Provides controlled install scenarios from the local application catalog only.
/// Scenarios are always bound to an exact mod id/version and revalidated on every read;
/// they are never loaded from a downloaded archive or another external source.
/// </summary>
public interface IInstallScenarioCatalog
{
    Task<InstallScenarioLookupResult> GetInstallScenarioAsync(
        string modId,
        string modVersion,
        CancellationToken cancellationToken = default);
}

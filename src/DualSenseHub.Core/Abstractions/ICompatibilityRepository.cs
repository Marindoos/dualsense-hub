using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Abstractions;

public interface ICompatibilityRepository
{
    Task<IReadOnlyList<CompatibilityEntry>> GetEntriesBySteamAppIdAsync(
        int steamAppId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CompatibilityEntry>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<CompatibilityCatalogState?> GetCatalogStateAsync(CancellationToken cancellationToken = default);
}

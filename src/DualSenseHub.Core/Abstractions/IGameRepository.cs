using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Abstractions;

public interface IGameRepository
{
    Task<IReadOnlyList<Game>> GetAllAsync(CancellationToken cancellationToken = default);
    Task UpsertAsync(IEnumerable<Game> games, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves scanned games and clears IsInstalled only for games located in libraries that were fully scanned.
    /// Existing records are retained as history and are never deleted.
    /// </summary>
    Task ApplyScanResultAsync(GameScanResult scanResult, CancellationToken cancellationToken = default);
}

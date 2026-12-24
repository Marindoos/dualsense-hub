using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Abstractions;

public interface IGameScanner
{
    Task<GameScanResult> ScanAsync(CancellationToken cancellationToken = default);
}

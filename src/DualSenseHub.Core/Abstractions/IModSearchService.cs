using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Abstractions;

/// <summary>
/// Searches the local compatibility catalog and all configured external providers.
/// The local catalog is consulted even if providers fail, time out or hit rate limits.
/// </summary>
public interface IModSearchService
{
    Task<ModSearchResponse> SearchAsync(ModSearchRequest request, CancellationToken cancellationToken = default);
}

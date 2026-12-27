using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Abstractions;

/// <summary>
/// Adapter for one search source (for example, an official public API).
/// Contract:
/// <list type="bullet">
/// <item>Returns normalized candidates preserving original page links; never returns trust promotion.</item>
/// <item>Returns a structured <see cref="ModSearchSourceStatus"/> for API, rate limit, timeout and invalid data failures.</item>
/// <item>Does not throw for expected source failures; caller cancellation is propagated via <see cref="OperationCanceledException"/>.</item>
/// </list>
/// </summary>
public interface IModSearchProvider
{
    string SourceId { get; }
    string DisplayName { get; }

    Task<ModSearchProviderResult> SearchAsync(
        ModSearchRequest request,
        CancellationToken cancellationToken = default);
}

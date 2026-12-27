using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModSearch.Tests;

internal sealed class FakeCompatibilityRepository : ICompatibilityRepository
{
    public Func<int, CancellationToken, Task<IReadOnlyList<CompatibilityEntry>>>? ByAppIdHandler { get; set; }

    public Func<CancellationToken, Task<IReadOnlyList<CompatibilityEntry>>>? AllHandler { get; set; }

    public List<int> RequestedAppIds { get; } = [];

    public int GetEntriesByAppIdCalls { get; private set; }

    public int GetAllCalls { get; private set; }

    public Task<IReadOnlyList<CompatibilityEntry>> GetEntriesBySteamAppIdAsync(
        int steamAppId,
        CancellationToken cancellationToken = default)
    {
        GetEntriesByAppIdCalls++;
        RequestedAppIds.Add(steamAppId);
        return ByAppIdHandler is not null
            ? ByAppIdHandler(steamAppId, cancellationToken)
            : Task.FromResult<IReadOnlyList<CompatibilityEntry>>([]);
    }

    public Task<IReadOnlyList<CompatibilityEntry>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        GetAllCalls++;
        return AllHandler is not null
            ? AllHandler(cancellationToken)
            : Task.FromResult<IReadOnlyList<CompatibilityEntry>>([]);
    }

    public Task<CompatibilityCatalogState?> GetCatalogStateAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult<CompatibilityCatalogState?>(null);
    }
}

internal sealed class FakeModSearchProvider : IModSearchProvider
{
    private readonly Func<ModSearchRequest, CancellationToken, Task<ModSearchProviderResult>> _handler;

    public FakeModSearchProvider(
        string sourceId,
        string displayName,
        Func<ModSearchRequest, CancellationToken, Task<ModSearchProviderResult>> handler)
    {
        SourceId = sourceId;
        DisplayName = displayName;
        _handler = handler;
    }

    public string SourceId { get; }

    public string DisplayName { get; }

    public int CallCount { get; private set; }

    public ModSearchRequest? LastRequest { get; private set; }

    public Task<ModSearchProviderResult> SearchAsync(
        ModSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        CallCount++;
        LastRequest = request;
        return _handler(request, cancellationToken);
    }
}

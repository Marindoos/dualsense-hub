using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Tests;

public sealed class ModSearchModelTests
{
    [Fact]
    public void SearchResponse_TreatsPartialSuccessAsSourceWarning()
    {
        var response = new ModSearchResponse(
            [],
            [
                new ModSearchSourceState(
                    "nexusmods",
                    "Nexus Mods",
                    ModSearchSourceStatus.PartialSuccess,
                    0,
                    "Часть запросов не выполнена.")
            ]);

        Assert.True(response.HasSourceFailures);
        Assert.Equal(ModSearchSourceStatus.PartialSuccess, Assert.Single(response.Sources).Status);
        Assert.NotEqual(ModSearchSourceStatus.Succeeded, ModSearchSourceStatus.PartialSuccess);
        Assert.NotEqual(ModSearchSourceStatus.Failed, ModSearchSourceStatus.PartialSuccess);
    }

    [Fact]
    public void SearchResponse_SucceededEmptySourceHasNoSourceFailures()
    {
        var response = new ModSearchResponse(
            [],
            [
                new ModSearchSourceState(
                    ModSearchSourceIds.LocalCatalog,
                    "Локальный каталог",
                    ModSearchSourceStatus.Succeeded,
                    0)
            ]);

        Assert.False(response.HasSourceFailures);
    }
}

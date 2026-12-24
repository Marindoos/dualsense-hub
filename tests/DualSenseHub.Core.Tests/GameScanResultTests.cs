using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Tests;

public sealed class GameScanResultTests
{
    [Fact]
    public void ScanResult_PreservesGamesIssuesAndCompletionTime()
    {
        var completedAt = DateTimeOffset.UtcNow;
        var game = new Game
        {
            SteamAppId = 42,
            Name = "Test Game",
            InstallPath = @"C:\Games\Test",
            DiscoverySource = "Steam",
            LastScannedAt = completedAt
        };
        var issue = new GameScanIssue("steamapps", "Unreadable manifest");
        var result = new GameScanResult([game], [issue], completedAt, [@"C:\Steam"]);

        Assert.Same(game, Assert.Single(result.Games));
        Assert.True(game.IsInstalled);
        Assert.Same(issue, Assert.Single(result.Issues));
        Assert.Equal(completedAt, result.CompletedAt);
        Assert.Equal(new[] { @"C:\Steam" }, result.FullyScannedLibraryPaths);
    }
}

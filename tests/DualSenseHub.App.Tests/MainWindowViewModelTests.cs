using System.Runtime.ExceptionServices;
using DualSenseHub.App.ViewModels;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using Serilog;

namespace DualSenseHub.App.Tests;

public sealed class MainWindowViewModelTests
{
    [Fact]
    public void LoadAsync_ShowsOnlyInstalledGamesAndKeepsSearchAndCounterConsistent()
    {
        RunOnSta(() =>
        {
            var repository = new FakeGameRepository(
            [
                CreateGame(1, "Alpha Game", isInstalled: true),
                CreateGame(2, "Beta Game", isInstalled: true),
                CreateGame(3, "Removed Game", isInstalled: false)
            ]);
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = new MainWindowViewModel(new FakeScanner([]), repository, logger);

            viewModel.LoadAsync().GetAwaiter().GetResult();

            Assert.Equal(2, viewModel.Games.Count);
            Assert.Equal(2, viewModel.GamesView.Cast<Game>().Count());
            Assert.All(viewModel.Games, game => Assert.True(game.IsInstalled));
            Assert.Contains("2", viewModel.Status);
            Assert.Equal(3, repository.StoredGames.Count);

            viewModel.SearchText = "Alpha";

            var visibleGame = Assert.Single(viewModel.GamesView.Cast<Game>());
            Assert.Equal(1, visibleGame.SteamAppId);
        });
    }

    [Fact]
    public void ScanCommand_RefreshesListWithOnlyInstalledGames()
    {
        RunOnSta(() =>
        {
            var repository = new FakeGameRepository([CreateGame(1, "Removed Game", isInstalled: false)]);
            var scanner = new FakeScanner([CreateGame(2, "New Game", isInstalled: true)]);
            using var logger = new LoggerConfiguration().CreateLogger();
            var viewModel = new MainWindowViewModel(scanner, repository, logger);

            viewModel.ScanCommand.Execute(null);

            var visibleGame = Assert.Single(viewModel.Games);
            Assert.Equal(2, visibleGame.SteamAppId);
            Assert.True(visibleGame.IsInstalled);
            Assert.Single(viewModel.GamesView.Cast<Game>());
            Assert.Equal(2, repository.StoredGames.Count);
            Assert.False(repository.StoredGames.Single(game => game.SteamAppId == 1).IsInstalled);
        });
    }

    private static Game CreateGame(int appId, string name, bool isInstalled) => new()
    {
        SteamAppId = appId,
        Name = name,
        InstallPath = $@"C:\Games\{name}",
        InstalledVersion = "1",
        DiscoverySource = "Steam",
        LastScannedAt = DateTimeOffset.UtcNow,
        IsInstalled = isInstalled
    };

    private static void RunOnSta(Action action)
    {
        ExceptionDispatchInfo? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                captured = ExceptionDispatchInfo.Capture(exception);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        captured?.Throw();
    }

    private sealed class FakeScanner(IReadOnlyList<Game> games) : IGameScanner
    {
        public Task<GameScanResult> ScanAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new GameScanResult(games, [], DateTimeOffset.UtcNow, [@"C:\Steam"]));
        }
    }

    private sealed class FakeGameRepository : IGameRepository
    {
        private readonly List<Game> _games;

        public FakeGameRepository(IEnumerable<Game> games)
        {
            _games = games.ToList();
        }

        public IReadOnlyList<Game> StoredGames => _games;

        public Task<IReadOnlyList<Game>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<Game>>(_games.ToArray());
        }

        public Task UpsertAsync(IEnumerable<Game> games, CancellationToken cancellationToken = default)
        {
            foreach (var game in games)
            {
                ApplyScannedGame(game);
            }

            return Task.CompletedTask;
        }

        public Task ApplyScanResultAsync(GameScanResult scanResult, CancellationToken cancellationToken = default)
        {
            foreach (var game in scanResult.Games)
            {
                ApplyScannedGame(game);
            }

            var fullyScanned = scanResult.FullyScannedLibraryPaths ?? [];
            foreach (var existing in _games.Where(game => game.IsInstalled))
            {
                if (!scanResult.Games.Any(scanned => scanned.SteamAppId == existing.SteamAppId)
                    && fullyScanned.Any(library => existing.InstallPath.StartsWith(library, StringComparison.OrdinalIgnoreCase)))
                {
                    existing.IsInstalled = false;
                }
            }

            return Task.CompletedTask;
        }

        private void ApplyScannedGame(Game game)
        {
            var existing = _games.FirstOrDefault(candidate => candidate.SteamAppId == game.SteamAppId);
            if (existing is null)
            {
                _games.Add(game);
            }
            else
            {
                existing.Name = game.Name;
                existing.InstallPath = game.InstallPath;
                existing.InstalledVersion = game.InstalledVersion;
                existing.DiscoverySource = game.DiscoverySource;
                existing.LastScannedAt = game.LastScannedAt;
                existing.IsInstalled = game.IsInstalled;
            }
        }
    }
}

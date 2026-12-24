using DualSenseHub.Core.Models;
using DualSenseHub.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DualSenseHub.Database.Tests;

public sealed class GameRepositoryTests
{
    [Fact]
    public async Task InitializeAsync_AppliesMigrationAndCreatesMetadata()
    {
        using var fixture = new DatabaseFixture();
        var options = DatabaseOptions.Create(fixture.DatabasePath);

        await DatabaseInitializer.InitializeAsync(options);

        await using var db = new HubDbContext(options);
        Assert.True(await db.Database.CanConnectAsync());
        Assert.Equal(1, await db.DatabaseMetadata.CountAsync());
        Assert.Equal(1, (await db.DatabaseMetadata.SingleAsync()).SchemaVersion);
    }

    [Fact]
    public async Task UpsertAsync_UpdatesExistingGameWithoutDuplicates()
    {
        using var fixture = new DatabaseFixture();
        var options = DatabaseOptions.Create(fixture.DatabasePath);
        await DatabaseInitializer.InitializeAsync(options);
        var repository = new GameRepository(options);

        await repository.UpsertAsync([CreateGame("Original Name", "10")]);
        await repository.UpsertAsync([CreateGame("Updated Name", "11")]);

        var games = await repository.GetAllAsync();
        var game = Assert.Single(games);
        Assert.Equal("Updated Name", game.Name);
        Assert.Equal("11", game.InstalledVersion);
        Assert.Equal("Steam", game.DiscoverySource);
        Assert.True(game.IsInstalled);
    }

    [Fact]
    public async Task Migration_BackfillsIsInstalledForExistingRows()
    {
        using var fixture = new DatabaseFixture();
        var options = DatabaseOptions.Create(fixture.DatabasePath);
        await using var db = new HubDbContext(options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261224084506_InitialCreate");
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO Games (SteamAppId, Name, InstallPath, InstalledVersion, DiscoverySource, LastScannedAt) " +
            "VALUES (42, 'Legacy Game', 'C:\\Games\\Legacy', '1', 'Steam', '2026-12-24T00:00:00+00:00')");

        await migrator.MigrateAsync();

        var game = await db.Games.AsNoTracking().SingleAsync();
        Assert.True(game.IsInstalled);
    }

    [Fact]
    public async Task ApplyScanResultAsync_MarksOnlyGamesInFullyScannedLibrariesAndKeepsHistory()
    {
        using var fixture = new DatabaseFixture();
        var options = DatabaseOptions.Create(fixture.DatabasePath);
        await DatabaseInitializer.InitializeAsync(options);
        var repository = new GameRepository(options);

        await repository.UpsertAsync([
            CreateGame("Root Game", "10", appId: 1, installPath: @"C:\Steam\steamapps\common\Root"),
            CreateGame("Secondary Game", "20", appId: 2, installPath: @"C:\SteamLibrary\steamapps\common\Secondary"),
            CreateGame("Disabled Library Game", "30", appId: 3, installPath: @"D:\SteamLibrary\steamapps\common\Disabled"),
            CreateGame("Partially Scanned Game", "40", appId: 4, installPath: @"E:\SteamLibrary\steamapps\common\Partial")
        ]);

        await repository.ApplyScanResultAsync(new GameScanResult(
            [
                CreateGame("Root Game", "10", appId: 1, installPath: @"C:\Steam\steamapps\common\Root"),
                CreateGame("Partially Scanned Game", "40", appId: 4, installPath: @"E:\SteamLibrary\steamapps\common\Partial")
            ],
            [new GameScanIssue(@"E:\SteamLibrary\steamapps", "Manifest пропущен")],
            DateTimeOffset.UtcNow,
            [@"C:\Steam", @"C:\SteamLibrary"]));

        var games = await repository.GetAllAsync();
        Assert.Equal(4, games.Count);
        Assert.True(games.Single(game => game.SteamAppId == 1).IsInstalled);
        Assert.False(games.Single(game => game.SteamAppId == 2).IsInstalled);
        Assert.True(games.Single(game => game.SteamAppId == 3).IsInstalled);
        Assert.True(games.Single(game => game.SteamAppId == 4).IsInstalled);

        await repository.ApplyScanResultAsync(new GameScanResult(
            [CreateGame("Secondary Game", "20", appId: 2, installPath: @"C:\SteamLibrary\steamapps\common\Secondary")],
            [],
            DateTimeOffset.UtcNow,
            [@"C:\SteamLibrary"]));

        games = await repository.GetAllAsync();
        Assert.Equal(4, games.Count);
        Assert.True(games.Single(game => game.SteamAppId == 2).IsInstalled);
        Assert.True(games.Single(game => game.SteamAppId == 1).IsInstalled);
    }

    [Fact]
    public async Task ApplyScanResultAsync_WhenLibraryIsUnavailableDoesNotMarkItsGamesRemoved()
    {
        using var fixture = new DatabaseFixture();
        var options = DatabaseOptions.Create(fixture.DatabasePath);
        await DatabaseInitializer.InitializeAsync(options);
        var repository = new GameRepository(options);
        await repository.UpsertAsync([
            CreateGame("Library Game", "10", appId: 7, installPath: @"D:\SteamLibrary\steamapps\common\LibraryGame")
        ]);

        await repository.ApplyScanResultAsync(new GameScanResult(
            [],
            [new GameScanIssue(@"D:\SteamLibrary", "Библиотека Steam недоступна.")],
            DateTimeOffset.UtcNow,
            []));

        var game = Assert.Single(await repository.GetAllAsync());
        Assert.True(game.IsInstalled);
    }

    private static Game CreateGame(
        string name,
        string version,
        int appId = 1234,
        string installPath = @"C:\Games\Example") => new()
    {
        SteamAppId = appId,
        Name = name,
        InstallPath = installPath,
        InstalledVersion = version,
        DiscoverySource = "Steam",
        LastScannedAt = DateTimeOffset.UtcNow
    };

    private sealed class DatabaseFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "DualSenseHub.DatabaseTests", Guid.NewGuid().ToString("N"));

        public DatabaseFixture()
        {
            Directory.CreateDirectory(_directory);
            DatabasePath = Path.Combine(_directory, "test.db");
        }

        public string DatabasePath { get; }

        public void Dispose()
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
    }
}

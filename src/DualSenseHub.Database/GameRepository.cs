using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace DualSenseHub.Database;

public sealed class GameRepository(DbContextOptions<HubDbContext> options) : IGameRepository
{
    public async Task<IReadOnlyList<Game>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var db = new HubDbContext(options);
        return await db.Games
            .AsNoTracking()
            .OrderBy(game => game.Name)
            .ToListAsync(cancellationToken);
    }

    public Task UpsertAsync(IEnumerable<Game> games, CancellationToken cancellationToken = default)
    {
        return SaveScanAsync(games, [], cancellationToken);
    }

    public Task ApplyScanResultAsync(GameScanResult scanResult, CancellationToken cancellationToken = default)
    {
        return SaveScanAsync(scanResult.Games, scanResult.FullyScannedLibraryPaths ?? [], cancellationToken);
    }

    private async Task SaveScanAsync(
        IEnumerable<Game> games,
        IReadOnlyList<string> fullyScannedLibraryPaths,
        CancellationToken cancellationToken)
    {
        var scannedGames = games
            .GroupBy(game => game.SteamAppId)
            .Select(group => group.Last())
            .ToArray();
        var scannedAppIds = scannedGames.Select(game => game.SteamAppId).ToHashSet();
        var normalizedLibraries = fullyScannedLibraryPaths
            .Select(TryNormalizePath)
            .Where(path => path is not null)
            .Select(path => path!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        await using var db = new HubDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var existingGames = await db.Games.ToListAsync(cancellationToken);
        var existingByAppId = existingGames.ToDictionary(game => game.SteamAppId);

        foreach (var scannedGame in scannedGames)
        {
            if (existingByAppId.TryGetValue(scannedGame.SteamAppId, out var existing))
            {
                existing.Name = scannedGame.Name;
                existing.InstallPath = scannedGame.InstallPath;
                existing.InstalledVersion = scannedGame.InstalledVersion;
                existing.DiscoverySource = scannedGame.DiscoverySource;
                existing.LastScannedAt = scannedGame.LastScannedAt;
                existing.IsInstalled = scannedGame.IsInstalled;
            }
            else
            {
                db.Games.Add(new Game
                {
                    SteamAppId = scannedGame.SteamAppId,
                    Name = scannedGame.Name,
                    InstallPath = scannedGame.InstallPath,
                    InstalledVersion = scannedGame.InstalledVersion,
                    DiscoverySource = scannedGame.DiscoverySource,
                    LastScannedAt = scannedGame.LastScannedAt,
                    IsInstalled = scannedGame.IsInstalled
                });
            }
        }

        foreach (var existing in existingGames)
        {
            if (!existing.IsInstalled || scannedAppIds.Contains(existing.SteamAppId))
            {
                continue;
            }

            if (normalizedLibraries.Any(library => IsWithinDirectory(existing.InstallPath, library)))
            {
                existing.IsInstalled = false;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static string? TryNormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsWithinDirectory(string candidate, string parent)
    {
        try
        {
            var relative = Path.GetRelativePath(Path.GetFullPath(parent), Path.GetFullPath(candidate));
            return !Path.IsPathRooted(relative)
                && relative != ".."
                && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
    }
}

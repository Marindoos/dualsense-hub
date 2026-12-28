using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace DualSenseHub.Database;

public sealed class CompatibilityRepository(DbContextOptions<HubDbContext> options) : ICompatibilityRepository
{
    public Task<IReadOnlyList<CompatibilityEntry>> GetEntriesBySteamAppIdAsync(
        int steamAppId,
        CancellationToken cancellationToken = default)
    {
        return QueryEntriesAsync(entries => entries.Where(entry => entry.SteamAppId == steamAppId), cancellationToken);
    }

    public Task<IReadOnlyList<CompatibilityEntry>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return QueryEntriesAsync(entries => entries, cancellationToken);
    }

    public async Task<CompatibilityCatalogState?> GetCatalogStateAsync(CancellationToken cancellationToken = default)
    {
        await using var db = new HubDbContext(options);
        await using var transaction = await BeginDeferredReadTransactionAsync(db, cancellationToken);
        var metadata = await db.DatabaseMetadata
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == 1, cancellationToken);
        if (metadata is null)
        {
            return null;
        }

        var entryCount = await db.CompatibilityEntries.CountAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new CompatibilityCatalogState(
            metadata.SchemaVersion,
            metadata.CompatibilityCatalogVersion,
            metadata.CatalogUpdatedAt,
            entryCount);
    }

    private async Task<IReadOnlyList<CompatibilityEntry>> QueryEntriesAsync(
        Func<IQueryable<CompatibilityEntry>, IQueryable<CompatibilityEntry>> filter,
        CancellationToken cancellationToken)
    {
        await using var db = new HubDbContext(options);
        await using var transaction = await BeginDeferredReadTransactionAsync(db, cancellationToken);
        var query = db.CompatibilityEntries
            .AsNoTracking()
            .AsSplitQuery()
            .Include(entry => entry.Features)
            .Include(entry => entry.Sources)
            .Include(entry => entry.Mods)
                .ThenInclude(mod => mod.Features)
            .Include(entry => entry.Mods)
                .ThenInclude(mod => mod.Versions);
        var result = await filter(query)
            .OrderBy(entry => entry.Id)
            .ToListAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    internal static async Task<IDbContextTransaction> BeginDeferredReadTransactionAsync(
        HubDbContext db,
        CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        var sqliteTransaction = connection.BeginTransaction(deferred: true);
        try
        {
            var transaction = await db.Database.UseTransactionAsync(sqliteTransaction, cancellationToken);
            if (transaction is null)
            {
                await sqliteTransaction.DisposeAsync();
                throw new InvalidOperationException("Не удалось открыть транзакцию чтения каталога.");
            }

            return transaction;
        }
        catch
        {
            await sqliteTransaction.DisposeAsync();
            throw;
        }
    }
}

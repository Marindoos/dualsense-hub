using System.Security.Cryptography;
using System.Text;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace DualSenseHub.Database;

public sealed class CompatibilityCatalogImporter(
    DbContextOptions<HubDbContext> options,
    IInstallScenarioValidator scenarioValidator) : ICompatibilityCatalogImporter
{
    private readonly IInstallScenarioValidator _scenarioValidator =
        scenarioValidator ?? throw new ArgumentNullException(nameof(scenarioValidator));

    public async Task<CompatibilityImportResult> ImportAsync(
        string json,
        CancellationToken cancellationToken = default)
    {
        var issues = new List<CompatibilityValidationIssue>();
        var parsed = CompatibilityCatalogJsonParser.Parse(json, _scenarioValidator, issues);
        if (parsed is null)
        {
            return new CompatibilityImportResult(false, null, 0, issues);
        }

        var contentHash = ComputeSha256(json);
        await using var db = new HubDbContext(options);
        IDbContextTransaction? transaction = null;
        try
        {
            transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var current = await db.CatalogVersions
                .AsNoTracking()
                .SingleOrDefaultAsync(version => version.IsCurrent, cancellationToken);
            var currentFreshness = current is null ? (DateTimeOffset?)null : GetFreshnessWatermark(current);

            if (current is not null && currentFreshness is not null && IsStale(parsed, currentFreshness.Value))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Failure(
                    "$.updated_at",
                    $"Документ устарел: updated_at {parsed.UpdatedAt:O} раньше времени текущей версии \"{current.DatabaseVersion}\" ({currentFreshness.Value:O}). Возврат к предыдущей версии выполняется через откат.");
            }

            // A date-only timestamp on the current calendar day is accepted after a timestamped version,
            // but it must not lower the freshness floor: otherwise a later earlier time on the same day
            // would slip past the monotonic check.
            var freshnessWatermark = currentFreshness is null
                ? parsed.UpdatedAt
                : MaxTimestamp(currentFreshness.Value, parsed.UpdatedAt);

            var existing = await db.CatalogVersions
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    version => version.DatabaseVersion == parsed.DatabaseVersion,
                    cancellationToken);

            if (existing is not null)
            {
                if (!string.Equals(existing.ContentHash, contentHash, StringComparison.OrdinalIgnoreCase))
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return Failure(
                        "$.database_version",
                        $"Версия каталога \"{parsed.DatabaseVersion}\" уже импортирована с другим содержимым.");
                }

                if (existing.IsCurrent)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return new CompatibilityImportResult(
                        true,
                        parsed.DatabaseVersion,
                        parsed.Entries.Count,
                        []);
                }

                var importedAt = DateTimeOffset.UtcNow;
                var previousOfReactivated = existing.PreviousVersionId;
                var successorId = await FindSuccessorInCurrentActivationChainAsync(
                    db,
                    current,
                    existing.Id,
                    cancellationToken);
                await ReplaceCatalogDataAsync(db, parsed.Entries, cancellationToken);
                await db.CatalogVersions
                    .Where(version => version.IsCurrent)
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(version => version.IsCurrent, false),
                        cancellationToken);
                if (successorId is not null)
                {
                    // Move the reactivated version to the head of the chain and splice its old successor
                    // to the reactivated version's previous node, so the activation history stays acyclic.
                    await db.CatalogVersions
                        .Where(version => version.Id == successorId.Value)
                        .ExecuteUpdateAsync(
                            setters => setters.SetProperty(
                                version => version.PreviousVersionId,
                                previousOfReactivated),
                            cancellationToken);
                }

                await db.CatalogVersions
                    .Where(version => version.Id == existing.Id)
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(version => version.IsCurrent, true)
                            .SetProperty(version => version.PreviousVersionId, current?.Id)
                            .SetProperty(version => version.FreshnessWatermark, freshnessWatermark)
                            .SetProperty(version => version.ImportedAt, importedAt),
                        cancellationToken);

                await UpdateMetadataAsync(db, parsed.DatabaseVersion, parsed.UpdatedAt, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new CompatibilityImportResult(
                    true,
                    parsed.DatabaseVersion,
                    parsed.Entries.Count,
                    []);
            }

            var newImportedAt = DateTimeOffset.UtcNow;
            await ReplaceCatalogDataAsync(db, parsed.Entries, cancellationToken);
            await db.CatalogVersions
                .Where(version => version.IsCurrent)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(version => version.IsCurrent, false),
                    cancellationToken);

            db.CatalogVersions.Add(new CatalogVersion
            {
                DatabaseVersion = parsed.DatabaseVersion,
                SchemaVersion = parsed.SchemaVersion,
                UpdatedAt = parsed.UpdatedAt,
                FreshnessWatermark = freshnessWatermark,
                ImportedAt = newImportedAt,
                ContentHash = contentHash,
                PayloadJson = json,
                IsCurrent = true,
                PreviousVersionId = current?.Id
            });

            await UpdateMetadataAsync(db, parsed.DatabaseVersion, parsed.UpdatedAt, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new CompatibilityImportResult(
                true,
                parsed.DatabaseVersion,
                parsed.Entries.Count,
                []);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            await SafeRollbackAsync(transaction);
            return Failure("$", "Не удалось сохранить каталог.", exception);
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }
    }

    public async Task<CompatibilityImportResult> RollbackToPreviousVersionAsync(
        CancellationToken cancellationToken = default)
    {
        await using var db = new HubDbContext(options);
        IDbContextTransaction? transaction = null;
        try
        {
            transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var current = await db.CatalogVersions
                .AsNoTracking()
                .SingleOrDefaultAsync(version => version.IsCurrent, cancellationToken);
            if (current is null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Failure("$", "Текущая версия каталога не найдена.");
            }

            CatalogVersion? target = null;
            if (current.PreviousVersionId is not null)
            {
                target = await db.CatalogVersions
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        version => version.Id == current.PreviousVersionId.Value,
                        cancellationToken);
            }

            if (target is null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Failure("$", "Предыдущая версия каталога не найдена.");
            }

            if (await WouldCreateActivationCycleAsync(db, current.Id, target, cancellationToken))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Failure("$", "Откат невозможен: история активации каталога содержит цикл.");
            }

            var actualHash = ComputeSha256(target.PayloadJson);
            if (!string.Equals(actualHash, target.ContentHash, StringComparison.OrdinalIgnoreCase))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Failure("$.content_hash", "Целостность сохранённой версии каталога не подтверждена.");
            }

            // Integrity is verified before parsing; stored payloads bypass the new-import size limit
            // so catalogs accepted by earlier app versions remain restorable.
            var issues = new List<CompatibilityValidationIssue>();
            var parsed = CompatibilityCatalogJsonParser.ParseStoredPayload(
                target.PayloadJson,
                _scenarioValidator,
                issues);
            if (parsed is null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return new CompatibilityImportResult(false, null, 0, issues);
            }

            if (parsed.DatabaseVersion != target.DatabaseVersion || parsed.SchemaVersion != target.SchemaVersion)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Failure("$.database_version", "Сохранённая версия каталога не соответствует своим метаданным.");
            }

            await ReplaceCatalogDataAsync(db, parsed.Entries, cancellationToken);
            await db.CatalogVersions
                .Where(version => version.IsCurrent)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(version => version.IsCurrent, false),
                    cancellationToken);
            await db.CatalogVersions
                .Where(version => version.Id == target.Id)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(version => version.IsCurrent, true),
                    cancellationToken);
            await UpdateMetadataAsync(db, target.DatabaseVersion, parsed.UpdatedAt, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new CompatibilityImportResult(
                true,
                target.DatabaseVersion,
                parsed.Entries.Count,
                []);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            await SafeRollbackAsync(transaction);
            return Failure("$", "Не удалось восстановить предыдущую версию каталога.", exception);
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }
    }

    private static DateTimeOffset GetFreshnessWatermark(CatalogVersion version)
    {
        return version.FreshnessWatermark ?? version.UpdatedAt;
    }

    private static DateTimeOffset MaxTimestamp(DateTimeOffset left, DateTimeOffset right)
    {
        return left >= right ? left : right;
    }

    private static bool IsStale(ParsedCompatibilityCatalog parsed, DateTimeOffset currentFreshness)
    {
        if (parsed.UpdatedAtIsDateOnly)
        {
            return DateOnly.FromDateTime(parsed.UpdatedAt.UtcDateTime)
                < DateOnly.FromDateTime(currentFreshness.UtcDateTime);
        }

        return parsed.UpdatedAt < currentFreshness;
    }

    private static async Task<int?> FindSuccessorInCurrentActivationChainAsync(
        HubDbContext db,
        CatalogVersion? current,
        int reactivatedVersionId,
        CancellationToken cancellationToken)
    {
        if (current is null)
        {
            return null;
        }

        var versions = await db.CatalogVersions
            .AsNoTracking()
            .ToDictionaryAsync(version => version.Id, cancellationToken);
        var visited = new HashSet<int>();
        int? cursorId = current.Id;
        while (cursorId is not null)
        {
            if (!visited.Add(cursorId.Value))
            {
                throw new InvalidOperationException("История активации каталога содержит цикл.");
            }

            if (!versions.TryGetValue(cursorId.Value, out var node))
            {
                return null;
            }

            if (node.PreviousVersionId == reactivatedVersionId)
            {
                return node.Id;
            }

            cursorId = node.PreviousVersionId;
        }

        return null;
    }

    private static async Task<bool> WouldCreateActivationCycleAsync(
        HubDbContext db,
        int currentId,
        CatalogVersion target,
        CancellationToken cancellationToken)
    {
        var versions = await db.CatalogVersions
            .AsNoTracking()
            .ToDictionaryAsync(version => version.Id, cancellationToken);
        var visited = new HashSet<int>();
        int? cursorId = target.PreviousVersionId;
        while (cursorId is not null)
        {
            if (!visited.Add(cursorId.Value) || cursorId == currentId)
            {
                return true;
            }

            if (!versions.TryGetValue(cursorId.Value, out var node))
            {
                return false;
            }

            cursorId = node.PreviousVersionId;
        }

        return false;
    }

    private static async Task ReplaceCatalogDataAsync(
        HubDbContext db,
        IReadOnlyList<CompatibilityEntry> entries,
        CancellationToken cancellationToken)
    {
        await db.ModInstallScenarios.ExecuteDeleteAsync(cancellationToken);
        await db.ModVersions.ExecuteDeleteAsync(cancellationToken);
        await db.ModFeatures.ExecuteDeleteAsync(cancellationToken);
        await db.Mods.ExecuteDeleteAsync(cancellationToken);
        await db.CompatibilityFeatures.ExecuteDeleteAsync(cancellationToken);
        await db.SourceEvidence.ExecuteDeleteAsync(cancellationToken);
        await db.CompatibilityEntries.ExecuteDeleteAsync(cancellationToken);
        db.CompatibilityEntries.AddRange(entries);
    }

    private static async Task UpdateMetadataAsync(
        HubDbContext db,
        string databaseVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        var metadata = await db.DatabaseMetadata
            .SingleOrDefaultAsync(item => item.Id == 1, cancellationToken);
        if (metadata is null)
        {
            metadata = new DatabaseMetadata { Id = 1, SchemaVersion = 1 };
            db.DatabaseMetadata.Add(metadata);
        }

        metadata.CompatibilityCatalogVersion = databaseVersion;
        metadata.CatalogUpdatedAt = updatedAt;
    }

    private static async Task SafeRollbackAsync(IDbContextTransaction? transaction)
    {
        if (transaction is null)
        {
            return;
        }

        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch
        {
            // Preserve the original failure reported to the caller.
        }
    }

    private static CompatibilityImportResult Failure(string path, string message, Exception? exception = null)
    {
        return new CompatibilityImportResult(
            false,
            null,
            0,
            [new CompatibilityValidationIssue(path, message, exception?.ToString())]);
    }

    private static string ComputeSha256(string content)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

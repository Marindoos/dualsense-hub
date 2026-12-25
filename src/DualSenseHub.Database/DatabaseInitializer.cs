using System.Collections.Concurrent;
using DualSenseHub.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace DualSenseHub.Database;

public static class DatabaseInitializer
{
    private static readonly TimeSpan DefaultStartupLockTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MigrationTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(50);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ProcessLocks =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public static Task InitializeAsync(
        DbContextOptions<HubDbContext> options,
        CancellationToken cancellationToken = default)
    {
        return InitializeAsync(options, DefaultStartupLockTimeout, cancellationToken);
    }

    internal static async Task InitializeAsync(
        DbContextOptions<HubDbContext> options,
        TimeSpan startupLockTimeout,
        CancellationToken cancellationToken = default)
    {
        if (startupLockTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(startupLockTimeout));
        }

        await using var db = new HubDbContext(options);
        var connectionString = db.Database.GetDbConnection().ConnectionString;
        var lockPath = GetStartupLockPath(connectionString);
        var lockKey = lockPath ?? connectionString;
        var processLock = ProcessLocks.GetOrAdd(lockKey, static _ => new SemaphoreSlim(1, 1));

        using var startupGuard = await AcquireStartupGuardAsync(
            processLock,
            lockPath,
            startupLockTimeout,
            cancellationToken);

        // The startup guard excludes every other initializer for this database, including another app
        // process. Any row left in EF's migration lock table at this point belongs to a process that
        // crashed while migrating, because the OS releases the guard automatically on process exit.
        // Dropping the table is safe and idempotent: EF recreates it when it runs the next migration.
        await db.Database.ExecuteSqlRawAsync(
            "DROP TABLE IF EXISTS \"__EFMigrationsLock\";",
            cancellationToken);

        using (var migrationCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            migrationCts.CancelAfter(MigrationTimeout);
            try
            {
                await db.Database.MigrateAsync(migrationCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Инициализация базы данных не завершилась за {MigrationTimeout.TotalSeconds:0} с. " +
                    "Возможно, миграцию удерживает другой процесс; повторите запуск позже.");
            }
        }

        if (!await db.DatabaseMetadata.AnyAsync(cancellationToken))
        {
            db.DatabaseMetadata.Add(new DatabaseMetadata { Id = 1, SchemaVersion = 1 });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    internal static string BuildStartupLockPath(string databasePath)
    {
        return Path.GetFullPath(databasePath) + ".startup.lock";
    }

    private static string? GetStartupLockPath(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        var dataSource = builder.DataSource;
        if (string.IsNullOrWhiteSpace(dataSource)
            || string.Equals(dataSource, ":memory:", StringComparison.OrdinalIgnoreCase)
            || dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return BuildStartupLockPath(dataSource);
    }

    private static async Task<StartupGuard> AcquireStartupGuardAsync(
        SemaphoreSlim processLock,
        string? lockPath,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        var processLockAcquired = false;
        FileStream? fileLock = null;
        try
        {
            await processLock.WaitAsync(timeoutCts.Token);
            processLockAcquired = true;

            if (lockPath is not null)
            {
                var directory = Path.GetDirectoryName(lockPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                fileLock = await AcquireFileLockAsync(lockPath, timeoutCts.Token);
            }

            return new StartupGuard(processLock, fileLock);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            fileLock?.Dispose();
            if (processLockAcquired)
            {
                processLock.Release();
            }

            throw new TimeoutException(
                $"Не удалось получить блокировку запуска базы данных за {timeout.TotalSeconds:0.###} с. " +
                "Другой экземпляр приложения ещё выполняет инициализацию или миграцию.");
        }
        catch
        {
            fileLock?.Dispose();
            if (processLockAcquired)
            {
                processLock.Release();
            }

            throw;
        }
    }

    private static async Task<FileStream> AcquireFileLockAsync(
        string lockPath,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.None);
            }
            catch (IOException)
            {
                await Task.Delay(LockRetryDelay, cancellationToken);
            }
        }
    }

    private sealed class StartupGuard(SemaphoreSlim processLock, FileStream? fileLock) : IDisposable
    {
        public void Dispose()
        {
            fileLock?.Dispose();
            processLock.Release();
        }
    }
}

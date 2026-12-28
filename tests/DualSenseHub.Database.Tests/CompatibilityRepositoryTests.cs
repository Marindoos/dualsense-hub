using DualSenseHub.Core.Models;
using DualSenseHub.Database;
using DualSenseHub.ModInstaller;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Data.Common;

namespace DualSenseHub.Database.Tests;

public sealed class CompatibilityRepositoryTests
{
    [Fact]
    public async Task InitializeAsync_LeavesCompatibilityCatalogEmptyWithoutFabricatedEntries()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();

        var repository = new CompatibilityRepository(database.Options);
        Assert.Empty(await repository.GetAllAsync());
        var state = await repository.GetCatalogStateAsync();
        Assert.NotNull(state);
        Assert.Null(state.CatalogVersion);
        Assert.Null(state.UpdatedAt);
        Assert.Equal(0, state.EntryCount);
    }

    [Fact]
    public async Task Repository_RoundTripsEntriesWithUnknownValuesSourcesAndMultipleSolutions()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();

        await using (var db = new HubDbContext(database.Options))
        {
            db.CompatibilityEntries.AddRange(
                new CompatibilityEntry
                {
                    SteamAppId = 100,
                    GameName = "Game One",
                    Category = CompatibilityCategory.Native,
                    SupportStatus = CompatibilitySupportStatus.FullySupported,
                    TrustStatus = CompatibilityTrustStatus.Known,
                    Features =
                    [
                        new CompatibilityFeature { Feature = DualSenseFeature.PlayStationIcons, Value = true },
                        new CompatibilityFeature { Feature = DualSenseFeature.AdaptiveTriggers, Value = null }
                    ],
                    Sources =
                    [
                        new SourceEvidence
                        {
                            Source = "Official patch notes",
                            Url = "https://example.test/patch-notes",
                            Identifier = "patch-1",
                            RetrievedAt = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero)
                        },
                        new SourceEvidence { Source = "Local test catalog" }
                    ]
                },
                new CompatibilityEntry
                {
                    SteamAppId = 100,
                    GameName = "Game One",
                    Category = CompatibilityCategory.NativeMod,
                    SupportStatus = CompatibilitySupportStatus.PartiallySupported,
                    TrustStatus = CompatibilityTrustStatus.Verified,
                    Limitations = "Only partial controller support.",
                    Features =
                    [
                        new CompatibilityFeature { Feature = DualSenseFeature.PlayStationIcons, Value = true },
                        new CompatibilityFeature { Feature = DualSenseFeature.HapticFeedback, Value = false }
                    ],
                    Sources = [new SourceEvidence { Source = "Mod page", Url = "https://example.test/mod" }],
                    Mods =
                    [
                        new Mod
                        {
                            Id = "game-one-native-mod",
                            SteamAppId = 100,
                            Name = "Native Mod",
                            Description = "Adds DualSense support.",
                            Category = CompatibilityCategory.NativeMod,
                            SourceUrl = "https://example.test/mod",
                            DownloadUrl = "https://example.test/mod/download",
                            Version = "1.2.0",
                            Author = "Mod Author",
                            UpdatedAt = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero),
                            TrustStatus = CompatibilityTrustStatus.Verified,
                            InstallInstructions = "Copy files.",
                            UninstallInstructions = "Restore backup.",
                            Limitations = "Single player only.",
                            KnownConflicts = "Conflicts with other input mods.",
                            ExpectedSha256 = new string('a', 64),
                            Features =
                            [
                                new ModFeature { ModId = "game-one-native-mod", Feature = DualSenseFeature.PlayStationIcons, Value = true },
                                new ModFeature { ModId = "game-one-native-mod", Feature = DualSenseFeature.HapticFeedback, Value = false },
                                new ModFeature { ModId = "game-one-native-mod", Feature = DualSenseFeature.Gyroscope, Value = null }
                            ],
                            Versions =
                            [
                                new ModVersion
                                {
                                    ModId = "game-one-native-mod",
                                    Version = "1.2.0",
                                    DownloadUrl = "https://example.test/mod/download/1.2.0",
                                    SupportedGameVersions = "1.0-1.2",
                                    UpdatedAt = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero),
                                    ExpectedSha256 = new string('b', 64)
                                }
                            ]
                        }
                    ]
                },
                new CompatibilityEntry
                {
                    SteamAppId = 100,
                    GameName = "Game One",
                    Category = CompatibilityCategory.SteamInput,
                    SupportStatus = CompatibilitySupportStatus.Unknown,
                    TrustStatus = CompatibilityTrustStatus.Unverified,
                    Sources = [new SourceEvidence { Source = "Community report" }]
                },
                new CompatibilityEntry
                {
                    SteamAppId = 200,
                    GameName = "Game Two",
                    Category = CompatibilityCategory.Ds4Windows,
                    SupportStatus = CompatibilitySupportStatus.NotSupported,
                    TrustStatus = CompatibilityTrustStatus.Unverified,
                    Sources = [new SourceEvidence { Source = "Compatibility note" }]
                });
            await db.SaveChangesAsync();
        }

        var repository = new CompatibilityRepository(database.Options);
        var entries = await repository.GetEntriesBySteamAppIdAsync(100);

        Assert.Equal(3, entries.Count);
        var native = entries.Single(entry => entry.Category == CompatibilityCategory.Native);
        Assert.Equal(CompatibilitySolutionKind.Native, native.SolutionKind);
        Assert.Equal(CompatibilitySupportStatus.FullySupported, native.SupportStatus);
        Assert.Equal(CompatibilityTrustStatus.Known, native.TrustStatus);
        Assert.True(native.GetFeatureValue(DualSenseFeature.PlayStationIcons));
        Assert.Null(native.GetFeatureValue(DualSenseFeature.AdaptiveTriggers));
        Assert.Equal(2, native.Sources.Count);
        Assert.Contains(native.Sources, source => source.Source == "Official patch notes" && source.Url == "https://example.test/patch-notes");

        var modEntry = entries.Single(entry => entry.Category == CompatibilityCategory.NativeMod);
        Assert.Equal(CompatibilitySolutionKind.Modification, modEntry.SolutionKind);
        Assert.Equal(CompatibilitySupportStatus.PartiallySupported, modEntry.SupportStatus);
        Assert.Equal("Only partial controller support.", modEntry.Limitations);
        var mod = Assert.Single(modEntry.Mods);
        Assert.Equal("game-one-native-mod", mod.Id);
        Assert.Equal("https://example.test/mod", mod.SourceUrl);
        Assert.Equal("1.2.0", mod.Version);
        Assert.True(mod.GetFeatureValue(DualSenseFeature.PlayStationIcons));
        Assert.False(mod.GetFeatureValue(DualSenseFeature.HapticFeedback));
        Assert.Null(mod.GetFeatureValue(DualSenseFeature.Gyroscope));
        var version = Assert.Single(mod.Versions);
        Assert.Equal("1.2.0", version.Version);
        Assert.Equal("1.0-1.2", version.SupportedGameVersions);

        var steamInput = entries.Single(entry => entry.Category == CompatibilityCategory.SteamInput);
        Assert.Equal(CompatibilitySolutionKind.Emulation, steamInput.SolutionKind);
        Assert.Equal(CompatibilitySupportStatus.Unknown, steamInput.SupportStatus);
        Assert.Equal(CompatibilityTrustStatus.Unverified, steamInput.TrustStatus);

        var all = await repository.GetAllAsync();
        Assert.Equal(4, all.Count);
        Assert.Equal(CompatibilitySolutionKind.Emulation, all.Single(entry => entry.SteamAppId == 200).SolutionKind);
        Assert.Empty(await repository.GetEntriesBySteamAppIdAsync(999));

        await using (var db = new HubDbContext(database.Options))
        {
            var metadata = await db.DatabaseMetadata.SingleAsync(item => item.Id == 1);
            metadata.CompatibilityCatalogVersion = "1.0.0";
            metadata.CatalogUpdatedAt = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
            await db.SaveChangesAsync();
        }

        var state = await repository.GetCatalogStateAsync();
        Assert.NotNull(state);
        Assert.Equal(1, state.SchemaVersion);
        Assert.Equal("1.0.0", state.CatalogVersion);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero), state.UpdatedAt);
        Assert.Equal(4, state.EntryCount);
    }

    [Fact]
    public async Task Migration_RepeatedInitializationRecoversInterruptedPreviousLinkMigration()
    {
        using var database = new TestDatabase();
        string migrationScript;
        await using (var db = new HubDbContext(database.Options))
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261224140000_AddCompatibilityCatalog");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO CatalogVersions (DatabaseVersion, SchemaVersion, UpdatedAt, ImportedAt, ContentHash, PayloadJson, IsCurrent)
                VALUES ('1.0.0', 1, '2026-12-24 10:00:00+00:00', '2026-12-24 10:00:00+00:00', 'hash1', 'payload-1', 0),
                       ('2.0.0', 1, '2026-12-25 10:00:00+00:00', '2026-12-25 10:00:00+00:00', 'hash2', 'payload-2', 1);
                """);
            migrationScript = migrator.GenerateScript(
                "20261224140000_AddCompatibilityCatalog",
                "20261225120000_AddCatalogVersionPreviousLink");
        }

        var commitIndex = migrationScript.IndexOf("COMMIT;", StringComparison.OrdinalIgnoreCase);
        Assert.True(commitIndex > 0);
        var interruptedScript = migrationScript[..(commitIndex + "COMMIT;".Length)];

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = database.DatabasePath,
            Pooling = false
        }.ToString();
        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = interruptedScript;
            await command.ExecuteNonQueryAsync();
        }

        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*)
                FROM "__EFMigrationsHistory"
                WHERE "MigrationId" = '20261225120000_AddCatalogVersionPreviousLink'
                """;
            Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);
        }

        await DatabaseInitializer.InitializeAsync(database.Options);

        await using var verificationDb = new HubDbContext(database.Options);
        var versions = await verificationDb.CatalogVersions.AsNoTracking().OrderBy(version => version.Id).ToListAsync();
        Assert.Equal(2, versions.Count);
        Assert.Null(versions[0].PreviousVersionId);
        Assert.Equal(versions[0].Id, versions[1].PreviousVersionId);
        Assert.Equal(versions[0].UpdatedAt, versions[0].FreshnessWatermark);
        Assert.Equal(versions[1].UpdatedAt, versions[1].FreshnessWatermark);

        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var fkCommand = connection.CreateCommand();
            fkCommand.CommandText = """
                SELECT COUNT(*)
                FROM pragma_foreign_key_list('CatalogVersions')
                WHERE "from" = 'PreviousVersionId' AND "table" = 'CatalogVersions' AND "to" = 'Id'
                """;
            Assert.Equal(1L, (long)(await fkCommand.ExecuteScalarAsync())!);
            await using var checkCommand = connection.CreateCommand();
            checkCommand.CommandText = "PRAGMA foreign_key_check;";
            await using var reader = await checkCommand.ExecuteReaderAsync();
            Assert.False(await reader.ReadAsync());
        }
    }

    [Fact]
    public async Task Migration_RepeatedInitializationRecoversFromLegacyPartiallyAppliedMigrationState()
    {
        using var database = new TestDatabase();
        await using (var db = new HubDbContext(database.Options))
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261224140000_AddCompatibilityCatalog");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO CatalogVersions (DatabaseVersion, SchemaVersion, UpdatedAt, ImportedAt, ContentHash, PayloadJson, IsCurrent)
                VALUES ('1.0.0', 1, '2026-12-24 10:00:00+00:00', '2026-12-24 10:00:00+00:00', 'hash1', 'payload-1', 0),
                       ('2.0.0', 1, '2026-12-25 10:00:00+00:00', '2026-12-25 10:00:00+00:00', 'hash2', 'payload-2', 1);
                """);
        }

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = database.DatabasePath,
            Pooling = false
        }.ToString();
        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                ALTER TABLE "CatalogVersions" ADD "PreviousVersionId" INTEGER NULL;
                UPDATE "CatalogVersions"
                SET "PreviousVersionId" = (
                    SELECT previous."Id"
                    FROM "CatalogVersions" AS previous
                    WHERE previous."Id" < "CatalogVersions"."Id"
                    ORDER BY previous."Id" DESC
                    LIMIT 1
                );
                CREATE INDEX "IX_CatalogVersions_PreviousVersionId" ON "CatalogVersions" ("PreviousVersionId");
                CREATE TABLE "ef_temp_CatalogVersions" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_CatalogVersions" PRIMARY KEY AUTOINCREMENT,
                    "ContentHash" TEXT NOT NULL,
                    "DatabaseVersion" TEXT NOT NULL,
                    "ImportedAt" TEXT NOT NULL,
                    "IsCurrent" INTEGER NOT NULL,
                    "PayloadJson" TEXT NOT NULL,
                    "PreviousVersionId" INTEGER NULL,
                    "SchemaVersion" INTEGER NOT NULL,
                    "UpdatedAt" TEXT NOT NULL,
                    CONSTRAINT "FK_CatalogVersions_CatalogVersions_PreviousVersionId"
                        FOREIGN KEY ("PreviousVersionId") REFERENCES "CatalogVersions" ("Id") ON DELETE RESTRICT
                );
                INSERT INTO "ef_temp_CatalogVersions"
                    ("Id", "ContentHash", "DatabaseVersion", "ImportedAt", "IsCurrent", "PayloadJson", "PreviousVersionId", "SchemaVersion", "UpdatedAt")
                SELECT "Id", "ContentHash", "DatabaseVersion", "ImportedAt", "IsCurrent", "PayloadJson", "PreviousVersionId", "SchemaVersion", "UpdatedAt"
                FROM "CatalogVersions";
                """;
            await command.ExecuteNonQueryAsync();
        }

        await DatabaseInitializer.InitializeAsync(database.Options);
        await DatabaseInitializer.InitializeAsync(database.Options);

        await using var verificationDb = new HubDbContext(database.Options);
        var versions = await verificationDb.CatalogVersions.AsNoTracking().OrderBy(version => version.Id).ToListAsync();
        Assert.Equal(2, versions.Count);
        Assert.Null(versions[0].PreviousVersionId);
        Assert.Equal(versions[0].Id, versions[1].PreviousVersionId);

        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var tempTableCommand = connection.CreateCommand();
            tempTableCommand.CommandText = """
                SELECT COUNT(*)
                FROM sqlite_master
                WHERE type = 'table' AND name = 'ef_temp_CatalogVersions'
                """;
            Assert.Equal(0L, (long)(await tempTableCommand.ExecuteScalarAsync())!);
        }
    }

    [Fact]
    public async Task InitializeAsync_RecoversStaleMigrationLockAfterInterruptedStartup()
    {
        using var database = new TestDatabase();
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = database.DatabasePath,
            Pooling = false
        }.ToString();
        await using (var db = new HubDbContext(database.Options))
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261224140000_AddCompatibilityCatalog");
        }

        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS "__EFMigrationsLock" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK___EFMigrationsLock" PRIMARY KEY,
                    "Timestamp" TEXT NOT NULL
                );
                DELETE FROM "__EFMigrationsLock";
                INSERT INTO "__EFMigrationsLock" ("Id", "Timestamp")
                VALUES (1, '2026-12-25 10:00:00+00:00');
                """;
            await command.ExecuteNonQueryAsync();
        }

        await DatabaseInitializer.InitializeAsync(database.Options).WaitAsync(TimeSpan.FromSeconds(5));
        await DatabaseInitializer.InitializeAsync(database.Options).WaitAsync(TimeSpan.FromSeconds(5));

        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var lockRowCommand = connection.CreateCommand();
            lockRowCommand.CommandText = """
                SELECT COUNT(*)
                FROM "__EFMigrationsLock"
                """;
            Assert.Equal(0L, (long)(await lockRowCommand.ExecuteScalarAsync())!);

            await using var historyCommand = connection.CreateCommand();
            historyCommand.CommandText = """
                SELECT COUNT(*)
                FROM "__EFMigrationsHistory"
                WHERE "MigrationId" = '20261225130000_AddCatalogFreshnessWatermark'
                """;
            Assert.Equal(1L, (long)(await historyCommand.ExecuteScalarAsync())!);

            await using var columnCommand = connection.CreateCommand();
            columnCommand.CommandText = """
                SELECT COUNT(*)
                FROM pragma_table_info('CatalogVersions')
                WHERE "name" = 'FreshnessWatermark'
                """;
            Assert.Equal(1L, (long)(await columnCommand.ExecuteScalarAsync())!);
        }
    }

    [Fact]
    public async Task InitializeAsync_ConcurrentLaunchesSerializeAndBothSucceed()
    {
        using var database = new TestDatabase();

        await Task.WhenAll(
            DatabaseInitializer.InitializeAsync(database.Options),
            DatabaseInitializer.InitializeAsync(database.Options));

        await using var db = new HubDbContext(database.Options);
        Assert.Equal(1, await db.DatabaseMetadata.CountAsync());
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database.DatabasePath,
            Pooling = false
        }.ToString());
        await connection.OpenAsync();
        await using var historyCommand = connection.CreateCommand();
        historyCommand.CommandText = """
            SELECT COUNT(*)
            FROM "__EFMigrationsHistory"
            WHERE "MigrationId" = '20261225130000_AddCatalogFreshnessWatermark'
            """;
        Assert.Equal(1L, (long)(await historyCommand.ExecuteScalarAsync())!);

        await using var checkCommand = connection.CreateCommand();
        checkCommand.CommandText = "PRAGMA foreign_key_check;";
        await using var reader = await checkCommand.ExecuteReaderAsync();
        Assert.False(await reader.ReadAsync());
    }

    [Fact]
    public async Task InitializeAsync_DoesNotClearStaleLockWhileAnotherInstanceHoldsStartupGuard()
    {
        using var database = new TestDatabase();
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = database.DatabasePath,
            Pooling = false
        }.ToString();
        await using (var db = new HubDbContext(database.Options))
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261224140000_AddCompatibilityCatalog");
        }

        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS "__EFMigrationsLock" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK___EFMigrationsLock" PRIMARY KEY,
                    "Timestamp" TEXT NOT NULL
                );
                DELETE FROM "__EFMigrationsLock";
                INSERT INTO "__EFMigrationsLock" ("Id", "Timestamp")
                VALUES (1, '2026-12-25 10:00:00+00:00');
                """;
            await command.ExecuteNonQueryAsync();
        }

        var lockPath = DatabaseInitializer.BuildStartupLockPath(database.DatabasePath);
        await using (var heldLock = new FileStream(
            lockPath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None))
        {
            var exception = await Assert.ThrowsAsync<TimeoutException>(
                () => DatabaseInitializer.InitializeAsync(database.Options, TimeSpan.FromMilliseconds(300)));
            Assert.Contains("блокировку", exception.Message, StringComparison.OrdinalIgnoreCase);

            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();
            await using var rowCommand = connection.CreateCommand();
            rowCommand.CommandText = """
                SELECT COUNT(*)
                FROM "__EFMigrationsLock"
                """;
            Assert.Equal(1L, (long)(await rowCommand.ExecuteScalarAsync())!);

            await using var historyCommand = connection.CreateCommand();
            historyCommand.CommandText = """
                SELECT COUNT(*)
                FROM "__EFMigrationsHistory"
                WHERE "MigrationId" = '20261225120000_AddCatalogVersionPreviousLink'
                """;
            Assert.Equal(0L, (long)(await historyCommand.ExecuteScalarAsync())!);
        }

        await DatabaseInitializer.InitializeAsync(database.Options, TimeSpan.FromSeconds(5))
            .WaitAsync(TimeSpan.FromSeconds(5));

        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var rowCommand = connection.CreateCommand();
            rowCommand.CommandText = """
                SELECT COUNT(*)
                FROM "__EFMigrationsLock"
                """;
            Assert.Equal(0L, (long)(await rowCommand.ExecuteScalarAsync())!);
        }
    }

    [Fact]
    public async Task Repository_ReadsCommittedCatalogWhileConcurrentWriteTransactionIsOpen()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        Assert.True((await importer.ImportAsync(SingleEntryCatalogJson)).Succeeded);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = database.DatabasePath,
            Pooling = false,
            DefaultTimeout = 1
        }.ToString();
        await using (var setupConnection = new SqliteConnection(connectionString))
        {
            await setupConnection.OpenAsync();
            await using var walCommand = setupConnection.CreateCommand();
            walCommand.CommandText = "PRAGMA journal_mode = WAL;";
            await walCommand.ExecuteNonQueryAsync();
        }

        await using var writerConnection = new SqliteConnection(connectionString);
        await writerConnection.OpenAsync();
        await using (var beginCommand = writerConnection.CreateCommand())
        {
            beginCommand.CommandText = "BEGIN IMMEDIATE;";
            await beginCommand.ExecuteNonQueryAsync();
        }

        await using (var updateCommand = writerConnection.CreateCommand())
        {
            updateCommand.CommandText = """
                UPDATE "DatabaseMetadata"
                SET "CompatibilityCatalogVersion" = '9.9.9'
                WHERE "Id" = 1;
                """;
            await updateCommand.ExecuteNonQueryAsync();
        }

        var readOptions = new DbContextOptionsBuilder<HubDbContext>()
            .UseSqlite(connectionString)
            .Options;
        var repository = new CompatibilityRepository(readOptions);
        var entries = await repository.GetEntriesBySteamAppIdAsync(100);
        var allEntries = await repository.GetAllAsync();
        var state = await repository.GetCatalogStateAsync();

        Assert.Single(entries);
        Assert.Single(allEntries);
        Assert.NotNull(state);
        Assert.Equal("1.0.0", state.CatalogVersion);
        Assert.Equal(1, state.EntryCount);

        await using (var rollbackCommand = writerConnection.CreateCommand())
        {
            rollbackCommand.CommandText = "ROLLBACK;";
            await rollbackCommand.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Repository_SplitQueriesShareOneConsistentReadTransaction()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        Assert.True((await importer.ImportAsync(SingleEntryCatalogJson)).Succeeded);

        var setupConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = database.DatabasePath,
            Pooling = false
        }.ToString();
        await using (var setupConnection = new SqliteConnection(setupConnectionString))
        {
            await setupConnection.OpenAsync();
            await using var walCommand = setupConnection.CreateCommand();
            walCommand.CommandText = "PRAGMA journal_mode = WAL;";
            await walCommand.ExecuteNonQueryAsync();
        }

        var interceptor = new CatalogMutationInterceptor(setupConnectionString);
        var readOptions = new DbContextOptionsBuilder<HubDbContext>()
            .UseSqlite(setupConnectionString)
            .AddInterceptors(interceptor)
            .Options;
        var repository = new CompatibilityRepository(readOptions);

        var entries = await repository.GetEntriesBySteamAppIdAsync(100);

        Assert.True(interceptor.Mutated);
        var entry = Assert.Single(entries);
        var source = Assert.Single(entry.Sources);
        Assert.Equal("Original source", source.Source);

        await using var verificationDb = new HubDbContext(readOptions);
        var persistedSource = await verificationDb.SourceEvidence.AsNoTracking().SingleAsync();
        Assert.Equal("CHANGED", persistedSource.Source);
    }

    [Fact]
    public async Task Migration_AddCatalogVersionPreviousLinkBackfillsImportedHistory()
    {
        using var database = new TestDatabase();
        await using var db = new HubDbContext(database.Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261224140000_AddCompatibilityCatalog");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO CatalogVersions (DatabaseVersion, SchemaVersion, UpdatedAt, ImportedAt, ContentHash, PayloadJson, IsCurrent)
            VALUES ('1.0.0', 1, '2026-12-24 10:00:00+00:00', '2026-12-24 10:00:00+00:00', 'hash1', 'payload-1', 0),
                   ('2.0.0', 1, '2026-12-25 10:00:00+00:00', '2026-12-25 10:00:00+00:00', 'hash2', 'payload-2', 1);
            """);

        await migrator.MigrateAsync();

        var versions = await db.CatalogVersions.AsNoTracking().OrderBy(version => version.Id).ToListAsync();
        Assert.Equal(2, versions.Count);
        Assert.Null(versions[0].PreviousVersionId);
        Assert.Equal(versions[0].Id, versions[1].PreviousVersionId);
    }

    [Fact]
    public async Task Migration_AddCompatibilityCatalogPreservesPhase1Games()
    {
        using var database = new TestDatabase();
        await using var db = new HubDbContext(database.Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261224130000_AddGameIsInstalled");
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO Games (SteamAppId, Name, InstallPath, InstalledVersion, DiscoverySource, LastScannedAt, IsInstalled) " +
            "VALUES (42, 'Legacy Game', 'C:\\Games\\Legacy', '1', 'Steam', '2026-12-24T00:00:00+00:00', 1)");

        await migrator.MigrateAsync();

        var game = await db.Games.AsNoTracking().SingleAsync();
        Assert.Equal("Legacy Game", game.Name);
        Assert.True(game.IsInstalled);

        var entry = new CompatibilityEntry
        {
            SteamAppId = 42,
            GameName = "Legacy Game",
            Category = CompatibilityCategory.IconMod,
            SupportStatus = CompatibilitySupportStatus.PartiallySupported,
            TrustStatus = CompatibilityTrustStatus.Unverified,
            Sources = [new SourceEvidence { Source = "Test evidence" }]
        };
        db.CompatibilityEntries.Add(entry);
        await db.SaveChangesAsync();

        var repository = new CompatibilityRepository(database.Options);
        var loaded = Assert.Single(await repository.GetEntriesBySteamAppIdAsync(42));
        Assert.Equal(CompatibilityCategory.IconMod, loaded.Category);
        Assert.Single(loaded.Sources);
    }

    private const string SingleEntryCatalogJson = """
    {
      "schema_version": 1,
      "database_version": "1.0.0",
      "updated_at": "2026-12-24T10:00:00Z",
      "games": [
        {
          "steam_app_id": 100,
          "name": "Game One",
          "compatibility": [
            {
              "type": "native",
              "support_status": "fully_supported",
              "trust_status": "known",
              "features": {},
              "sources": [
                {
                  "source": "Original source",
                  "url": "https://example.test/source"
                }
              ]
            }
          ]
        }
      ]
    }
    """;

    private sealed class CatalogMutationInterceptor(string connectionString) : DbCommandInterceptor
    {
        public bool Mutated { get; private set; }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (!Mutated && command.CommandText.Contains("FROM \"CompatibilityEntries\"", StringComparison.Ordinal))
            {
                Mutated = true;
                await using var connection = new SqliteConnection(connectionString);
                await connection.OpenAsync(cancellationToken);
                await using var updateCommand = connection.CreateCommand();
                updateCommand.CommandText = """
                    UPDATE "SourceEvidence"
                    SET "Source" = 'CHANGED'
                    WHERE "Source" = 'Original source';
                    """;
                await updateCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            return result;
        }
    }
}

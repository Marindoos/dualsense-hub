using DualSenseHub.Core.Models;
using DualSenseHub.Database;
using DualSenseHub.ModInstaller;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;

namespace DualSenseHub.Database.Tests;

public sealed class CompatibilityCatalogImporterTests
{
    private const string VersionOneJson = """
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
              "type": "native_mod",
              "support_status": "partially_supported",
              "trust_status": "verified",
              "compatibility_confirmed": true,
              "limitations": "Single player only.",
              "features": {
                "playstation_icons": true,
                "adaptive_triggers": true,
                "haptic_feedback": false,
                "controller_speaker": null,
                "gyroscope": null
              },
              "sources": [
                {
                  "source": "Mod page",
                  "url": "https://example.test/mod",
                  "identifier": "mod-1",
                  "retrieved_at": "2026-12-23T09:30:00Z"
                }
              ],
              "mods": [
                {
                  "id": "game-one-dualsense-mod",
                  "name": "DualSense Mod",
                  "description": "Adds DualSense support.",
                  "category": "native_mod",
                  "source_url": "https://example.test/mod",
                  "download_url": "https://example.test/mod/download",
                  "version": "1.2.0",
                  "supported_game_versions": "1.0-1.2",
                  "author": "Author",
                  "updated_at": "2026-12-23T09:00:00Z",
                  "trust_status": "verified",
                  "compatibility_confirmed": true,
                  "installation_verified": true,
                  "install_instructions": "Copy files.",
                  "uninstall_instructions": "Restore backup.",
                  "limitations": "No multiplayer.",
                  "known_conflicts": "Other input mods.",
                  "expected_sha256": "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
                  "features": {
                    "playstation_icons": true,
                    "adaptive_triggers": true,
                    "gyroscope": null
                  },
                  "versions": [
                    {
                      "version": "1.2.0",
                      "download_url": "https://example.test/mod/download/1.2.0",
                      "supported_game_versions": "1.0-1.2",
                      "updated_at": "2026-12-23T09:00:00Z",
                      "expected_sha256": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
                    }
                  ]
                }
              ]
            },
            {
              "type": "steam_input",
              "support_status": "unknown",
              "trust_status": "unverified",
              "features": {
                "playstation_icons": null
              },
              "sources": [
                {
                  "source": "Community note",
                  "identifier": "community-note-1"
                }
              ]
            }
          ]
        }
      ]
    }
    """;

    private const string VersionTwoJson = """
    {
      "schema_version": 1,
      "database_version": "2.0.0",
      "updated_at": "2026-12-25T11:00:00Z",
      "games": [
        {
          "steam_app_id": 100,
          "name": "Game One",
          "compatibility": [
            {
              "type": "native",
              "support_status": "fully_supported",
              "trust_status": "known",
              "features": {
                "playstation_icons": true,
                "adaptive_triggers": true,
                "haptic_feedback": true,
                "controller_speaker": null,
                "gyroscope": null
              },
              "sources": [
                {
                  "source": "Official patch notes",
                  "url": "https://example.test/patch-notes"
                }
              ]
            }
          ]
        },
        {
          "steam_app_id": 200,
          "name": "Game Two",
          "compatibility": [
            {
              "type": "ds4windows",
              "support_status": "partially_supported",
              "trust_status": "unverified",
              "features": {
                "playstation_icons": null
              },
              "sources": [
                {
                  "source": "Community guide",
                  "url": "https://example.test/guide"
                }
              ]
            }
          ]
        }
      ]
    }
    """;

    private const string VersionThreeJson = """
    {
      "schema_version": 1,
      "database_version": "3.0.0",
      "updated_at": "2026-12-26T12:00:00Z",
      "games": [
        {
          "steam_app_id": 300,
          "name": "Game Three",
          "compatibility": [
            {
              "type": "icon_mod",
              "support_status": "partially_supported",
              "trust_status": "known",
              "features": {
                "playstation_icons": true
              },
              "sources": [
                {
                  "source": "Community mod page",
                  "url": "https://example.test/game-three-icons"
                }
              ]
            }
          ]
        }
      ]
    }
    """;

    [Fact]
    public async Task ImportAsync_ValidDocumentImportsCatalogMetadataAndPreservesGames()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var games = new GameRepository(database.Options);
        await games.UpsertAsync([CreateGame(100, "Game One")]);
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());

        var result = await importer.ImportAsync(VersionOneJson);

        Assert.True(result.Succeeded);
        Assert.Equal("1.0.0", result.DatabaseVersion);
        Assert.Equal(2, result.EntryCount);
        Assert.Empty(result.Issues);

        var repository = new CompatibilityRepository(database.Options);
        var entries = await repository.GetEntriesBySteamAppIdAsync(100);
        Assert.Equal(2, entries.Count);

        var modEntry = entries.Single(entry => entry.Category == CompatibilityCategory.NativeMod);
        Assert.Equal(CompatibilitySupportStatus.PartiallySupported, modEntry.SupportStatus);
        Assert.Equal(CompatibilityTrustStatus.Verified, modEntry.TrustStatus);
        Assert.Equal("Single player only.", modEntry.Limitations);
        Assert.Equal(CompatibilitySolutionKind.Modification, modEntry.SolutionKind);
        Assert.True(modEntry.GetFeatureValue(DualSenseFeature.AdaptiveTriggers));
        Assert.False(modEntry.GetFeatureValue(DualSenseFeature.HapticFeedback));
        Assert.Null(modEntry.GetFeatureValue(DualSenseFeature.Gyroscope));
        Assert.Contains(
            modEntry.Features,
            feature => feature.Feature == DualSenseFeature.ControllerSpeaker && feature.Value is null);
        var source = Assert.Single(modEntry.Sources);
        Assert.Equal("Mod page", source.Source);
        Assert.Equal("https://example.test/mod", source.Url);
        Assert.Equal("mod-1", source.Identifier);
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 9, 30, 0, TimeSpan.Zero), source.RetrievedAt);

        var mod = Assert.Single(modEntry.Mods);
        Assert.Equal("game-one-dualsense-mod", mod.Id);
        Assert.Equal("DualSense Mod", mod.Name);
        Assert.Equal("1.0-1.2", mod.SupportedGameVersions);
        Assert.Equal("https://example.test/mod", mod.SourceUrl);
        Assert.Equal("https://example.test/mod/download", mod.DownloadUrl);
        Assert.Equal(new string('a', 64), mod.ExpectedSha256);
        Assert.Equal("Copy files.", mod.InstallInstructions);
        Assert.Equal("Restore backup.", mod.UninstallInstructions);
        Assert.Equal("Other input mods.", mod.KnownConflicts);
        Assert.True(mod.GetFeatureValue(DualSenseFeature.PlayStationIcons));
        Assert.Null(mod.GetFeatureValue(DualSenseFeature.Gyroscope));
        var version = Assert.Single(mod.Versions);
        Assert.Equal("1.2.0", version.Version);
        Assert.Equal("1.0-1.2", version.SupportedGameVersions);
        Assert.Equal("https://example.test/mod/download/1.2.0", version.DownloadUrl);
        Assert.Equal(new string('b', 64), version.ExpectedSha256);

        var emulationEntry = entries.Single(entry => entry.Category == CompatibilityCategory.SteamInput);
        Assert.Equal(CompatibilitySupportStatus.Unknown, emulationEntry.SupportStatus);
        Assert.Equal(CompatibilityTrustStatus.Unverified, emulationEntry.TrustStatus);
        Assert.Equal(CompatibilitySolutionKind.Emulation, emulationEntry.SolutionKind);

        var state = await repository.GetCatalogStateAsync();
        Assert.NotNull(state);
        Assert.Equal(1, state.SchemaVersion);
        Assert.Equal("1.0.0", state.CatalogVersion);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero), state.UpdatedAt);
        Assert.Equal(2, state.EntryCount);

        await using var db = new HubDbContext(database.Options);
        var catalogVersion = await db.CatalogVersions.AsNoTracking().SingleAsync();
        Assert.Equal("1.0.0", catalogVersion.DatabaseVersion);
        Assert.Equal(1, catalogVersion.SchemaVersion);
        Assert.True(catalogVersion.IsCurrent);
        Assert.Equal(VersionOneJson, catalogVersion.PayloadJson);
        Assert.Equal(64, catalogVersion.ContentHash.Length);
        Assert.All(catalogVersion.ContentHash, character => Assert.True(Uri.IsHexDigit(character)));

        var storedGame = Assert.Single(await games.GetAllAsync());
        Assert.Equal(100, storedGame.SteamAppId);
        Assert.True(storedGame.IsInstalled);
    }

    [Fact]
    public async Task ImportAsync_MalformedUnsupportedOrIncompleteDocumentsLeaveCatalogUnchanged()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        Assert.True((await importer.ImportAsync(VersionOneJson)).Succeeded);

        var malformed = await importer.ImportAsync("{ not valid json");
        Assert.False(malformed.Succeeded);
        Assert.NotEmpty(malformed.Issues);
        await AssertCatalogVersionAsync(database, "1.0.0", 2);

        var unsupportedSchema = await importer.ImportAsync("""
        {
          "schema_version": 3,
          "database_version": "2.0.0",
          "updated_at": "2026-12-25T11:00:00Z",
          "games": []
        }
        """);
        Assert.False(unsupportedSchema.Succeeded);
        Assert.Contains(unsupportedSchema.Issues, issue => issue.Path == "$.schema_version");
        await AssertCatalogVersionAsync(database, "1.0.0", 2);

        var incomplete = await importer.ImportAsync("""
        {
          "schema_version": 1,
          "updated_at": "2026-12-25T11:00:00Z",
          "games": [
            {
              "steam_app_id": 200,
              "compatibility": []
            }
          ]
        }
        """);
        Assert.False(incomplete.Succeeded);
        Assert.Contains(incomplete.Issues, issue => issue.Path == "$.database_version");
        Assert.Contains(incomplete.Issues, issue => issue.Path == "$.games[0].name");
        await AssertCatalogVersionAsync(database, "1.0.0", 2);
    }

    [Fact]
    public async Task ImportAsync_InvalidValuesAndMissingSourcesAreRejectedWithoutPartialUpdate()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        Assert.True((await importer.ImportAsync(VersionOneJson)).Succeeded);

        var invalid = await importer.ImportAsync("""
        {
          "schema_version": 1,
          "database_version": "2.0.0",
          "updated_at": "not-a-date",
          "unexpected": true,
          "games": [
            {
              "steam_app_id": 200,
              "name": "Invalid Game",
              "compatibility": [
                {
                  "type": "super_native",
                  "support_status": "maybe",
                  "trust_status": "trusted",
                  "features": {
                    "playstation_icons": "yes",
                    "unknown_feature": true
                  },
                  "sources": []
                }
              ]
            }
          ]
        }
        """);

        Assert.False(invalid.Succeeded);
        Assert.Equal(0, invalid.EntryCount);
        Assert.Contains(invalid.Issues, issue => issue.Path == "$.updated_at");
        Assert.Contains(invalid.Issues, issue => issue.Path == "$.unexpected");
        Assert.Contains(invalid.Issues, issue => issue.Path == "$.games[0].compatibility[0].type");
        Assert.Contains(invalid.Issues, issue => issue.Path == "$.games[0].compatibility[0].support_status");
        Assert.Contains(invalid.Issues, issue => issue.Path == "$.games[0].compatibility[0].trust_status");
        Assert.Contains(invalid.Issues, issue => issue.Path == "$.games[0].compatibility[0].features.playstation_icons");
        Assert.Contains(invalid.Issues, issue => issue.Path == "$.games[0].compatibility[0].features.unknown_feature");
        Assert.Contains(
            invalid.Issues,
            issue => issue.Path == "$.games[0].compatibility[0].sources"
                && issue.Message.Contains("источник", StringComparison.OrdinalIgnoreCase));

        await AssertCatalogVersionAsync(database, "1.0.0", 2);
        var repository = new CompatibilityRepository(database.Options);
        Assert.Empty(await repository.GetEntriesBySteamAppIdAsync(200));
        Assert.Equal(2, (await repository.GetEntriesBySteamAppIdAsync(100)).Count);
    }

    [Fact]
    public async Task ImportAsync_UpdatedCatalogRemovesStaleEntriesAndKeepsHistoryAndGames()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var games = new GameRepository(database.Options);
        await games.UpsertAsync([CreateGame(100, "Game One")]);
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        Assert.True((await importer.ImportAsync(VersionOneJson)).Succeeded);

        var result = await importer.ImportAsync(VersionTwoJson);

        Assert.True(result.Succeeded);
        Assert.Equal("2.0.0", result.DatabaseVersion);
        Assert.Equal(2, result.EntryCount);

        var repository = new CompatibilityRepository(database.Options);
        var gameOneEntries = await repository.GetEntriesBySteamAppIdAsync(100);
        var gameOneEntry = Assert.Single(gameOneEntries);
        Assert.Equal(CompatibilityCategory.Native, gameOneEntry.Category);
        Assert.Equal(CompatibilitySupportStatus.FullySupported, gameOneEntry.SupportStatus);
        Assert.Equal(CompatibilityTrustStatus.Known, gameOneEntry.TrustStatus);
        Assert.Empty(gameOneEntry.Mods);
        var gameTwoEntry = Assert.Single(await repository.GetEntriesBySteamAppIdAsync(200));
        Assert.Equal(CompatibilityCategory.Ds4Windows, gameTwoEntry.Category);
        Assert.Equal(2, (await repository.GetAllAsync()).Count);

        var state = await repository.GetCatalogStateAsync();
        Assert.NotNull(state);
        Assert.Equal("2.0.0", state.CatalogVersion);
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.Zero), state.UpdatedAt);
        Assert.Equal(2, state.EntryCount);

        await using var db = new HubDbContext(database.Options);
        var catalogVersions = await db.CatalogVersions.AsNoTracking().OrderBy(version => version.Id).ToListAsync();
        Assert.Equal(2, catalogVersions.Count);
        Assert.Equal("1.0.0", catalogVersions[0].DatabaseVersion);
        Assert.False(catalogVersions[0].IsCurrent);
        Assert.Equal(VersionOneJson, catalogVersions[0].PayloadJson);
        Assert.Equal("2.0.0", catalogVersions[1].DatabaseVersion);
        Assert.True(catalogVersions[1].IsCurrent);
        Assert.Equal(VersionTwoJson, catalogVersions[1].PayloadJson);
        Assert.Equal(0, await db.Mods.CountAsync());
        Assert.Equal(0, await db.ModFeatures.CountAsync());
        Assert.Equal(0, await db.ModVersions.CountAsync());
        Assert.Equal(2, await db.SourceEvidence.CountAsync());
        Assert.Equal(2, await db.CompatibilityEntries.CountAsync());
        Assert.Single(await games.GetAllAsync());
    }

    [Fact]
    public async Task ImportAsync_EmptyCatalogIsValidAndClearsEntriesWithoutTouchingGames()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var games = new GameRepository(database.Options);
        await games.UpsertAsync([CreateGame(100, "Game One")]);
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        Assert.True((await importer.ImportAsync(VersionOneJson)).Succeeded);

        var result = await importer.ImportAsync("""
        {
          "schema_version": 1,
          "database_version": "2.0.0",
          "updated_at": "2026-12-25T11:00:00Z",
          "games": []
        }
        """);

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.EntryCount);
        var repository = new CompatibilityRepository(database.Options);
        Assert.Empty(await repository.GetAllAsync());
        var state = await repository.GetCatalogStateAsync();
        Assert.NotNull(state);
        Assert.Equal("2.0.0", state.CatalogVersion);
        Assert.Equal(0, state.EntryCount);
        Assert.Single(await games.GetAllAsync());
    }

    [Fact]
    public async Task ImportAsync_RejectsDuplicateDatabaseVersionWithoutChanges()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        Assert.True((await importer.ImportAsync(VersionOneJson)).Succeeded);

        var duplicate = await importer.ImportAsync("""
        {
          "schema_version": 1,
          "database_version": "1.0.0",
          "updated_at": "2026-12-25T11:00:00Z",
          "games": []
        }
        """);

        Assert.False(duplicate.Succeeded);
        Assert.Contains(
            duplicate.Issues,
            issue => issue.Path == "$.database_version"
                && issue.Message.Contains("уже импортирована", StringComparison.OrdinalIgnoreCase));
        await AssertCatalogVersionAsync(database, "1.0.0", 2);
    }

    [Fact]
    public async Task RollbackToPreviousVersionAsync_RestoresStoredCatalogAndPreservesHistory()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var games = new GameRepository(database.Options);
        await games.UpsertAsync([CreateGame(100, "Game One")]);
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        Assert.True((await importer.ImportAsync(VersionOneJson)).Succeeded);
        Assert.True((await importer.ImportAsync(VersionTwoJson)).Succeeded);

        var result = await importer.RollbackToPreviousVersionAsync();

        Assert.True(result.Succeeded);
        Assert.Equal("1.0.0", result.DatabaseVersion);
        Assert.Equal(2, result.EntryCount);

        var repository = new CompatibilityRepository(database.Options);
        var entries = await repository.GetEntriesBySteamAppIdAsync(100);
        Assert.Equal(2, entries.Count);
        var restoredModEntry = Assert.Single(
            entries,
            entry => entry.Category == CompatibilityCategory.NativeMod && entry.Mods.Count == 1);
        Assert.Equal(CompatibilityTrustStatus.Verified, restoredModEntry.TrustStatus);
        Assert.Equal(CompatibilityTrustStatus.Verified, restoredModEntry.Mods[0].TrustStatus);
        Assert.Contains(entries, entry => entry.Category == CompatibilityCategory.SteamInput);
        Assert.Empty(await repository.GetEntriesBySteamAppIdAsync(200));

        var state = await repository.GetCatalogStateAsync();
        Assert.NotNull(state);
        Assert.Equal("1.0.0", state.CatalogVersion);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero), state.UpdatedAt);
        Assert.Equal(2, state.EntryCount);

        await using (var db = new HubDbContext(database.Options))
        {
            var versions = await db.CatalogVersions.AsNoTracking().OrderBy(version => version.Id).ToListAsync();
            Assert.Equal(2, versions.Count);
            Assert.True(versions[0].IsCurrent);
            Assert.False(versions[1].IsCurrent);
        }

        var secondRollback = await importer.RollbackToPreviousVersionAsync();
        Assert.False(secondRollback.Succeeded);
        Assert.Contains(
            secondRollback.Issues,
            issue => issue.Message.Contains("Предыдущая версия каталога не найдена", StringComparison.OrdinalIgnoreCase));
        Assert.Single(await games.GetAllAsync());
    }

    [Fact]
    public async Task RollbackToPreviousVersionAsync_RejectsTamperedStoredPayload()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        Assert.True((await importer.ImportAsync(VersionOneJson)).Succeeded);
        Assert.True((await importer.ImportAsync(VersionTwoJson)).Succeeded);

        await using (var db = new HubDbContext(database.Options))
        {
            var firstVersion = await db.CatalogVersions.SingleAsync(version => version.DatabaseVersion == "1.0.0");
            firstVersion.PayloadJson = firstVersion.PayloadJson.Replace("Game One", "Tampered", StringComparison.Ordinal);
            await db.SaveChangesAsync();
        }

        var result = await importer.RollbackToPreviousVersionAsync();

        Assert.False(result.Succeeded);
        Assert.Contains(result.Issues, issue => issue.Path == "$.content_hash");
        await AssertCatalogVersionAsync(database, "2.0.0", 2, catalogVersionsCount: 2);
    }

    [Fact]
    public async Task ImportAsync_DatabaseFailureRollsBackWholeCatalogUpdate()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        Assert.True((await importer.ImportAsync(VersionOneJson)).Succeeded);

        await using (var db = new HubDbContext(database.Options))
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER fail_mod_insert
                BEFORE INSERT ON Mods
                WHEN NEW.Id = 'game-one-dualsense-mod'
                BEGIN
                    SELECT RAISE(ABORT, 'simulated failure');
                END;
                """);
        }

        var failingVersion = VersionOneJson
            .Replace("\"database_version\": \"1.0.0\"", "\"database_version\": \"3.0.0\"", StringComparison.Ordinal)
            .Replace("\"updated_at\": \"2026-12-24T10:00:00Z\"", "\"updated_at\": \"2026-12-26T10:00:00Z\"", StringComparison.Ordinal);

        var result = await importer.ImportAsync(failingVersion);

        Assert.False(result.Succeeded);
        var failureIssue = Assert.Single(result.Issues);
        Assert.Equal("$", failureIssue.Path);
        Assert.Equal("Не удалось сохранить каталог.", failureIssue.Message);
        Assert.DoesNotContain("simulated failure", failureIssue.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(failureIssue.TechnicalDetails);
        Assert.Contains("simulated failure", failureIssue.TechnicalDetails, StringComparison.OrdinalIgnoreCase);
        await AssertCatalogVersionAsync(database, "1.0.0", 2);

        var repository = new CompatibilityRepository(database.Options);
        var entries = await repository.GetEntriesBySteamAppIdAsync(100);
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, entry => entry.Category == CompatibilityCategory.NativeMod && entry.Mods.Count == 1);
        await using var verificationDb = new HubDbContext(database.Options);
        Assert.Equal(1, await verificationDb.CatalogVersions.CountAsync());
        Assert.Equal(1, await verificationDb.Mods.CountAsync(mod => mod.Id == "game-one-dualsense-mod"));
    }

    [Fact]
    public async Task ImportAsync_RollbackChainFollowsActivationHistoryInsteadOfImportOrder()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());

        Assert.True((await importer.ImportAsync(VersionOneJson)).Succeeded);
        Assert.True((await importer.ImportAsync(VersionTwoJson)).Succeeded);
        var firstRollback = await importer.RollbackToPreviousVersionAsync();
        Assert.True(firstRollback.Succeeded);
        Assert.Equal("1.0.0", firstRollback.DatabaseVersion);

        Assert.True((await importer.ImportAsync(VersionThreeJson)).Succeeded);

        await using (var db = new HubDbContext(database.Options))
        {
            var versions = await db.CatalogVersions.AsNoTracking().OrderBy(version => version.Id).ToListAsync();
            Assert.Equal(3, versions.Count);
            Assert.Null(versions[0].PreviousVersionId);
            Assert.Equal(versions[0].Id, versions[1].PreviousVersionId);
            Assert.Equal(versions[0].Id, versions[2].PreviousVersionId);
            Assert.Equal(versions[2].Id, versions.Single(version => version.IsCurrent).Id);
        }

        var secondRollback = await importer.RollbackToPreviousVersionAsync();

        Assert.True(secondRollback.Succeeded);
        Assert.Equal("1.0.0", secondRollback.DatabaseVersion);
        Assert.Equal(2, secondRollback.EntryCount);
        await AssertCatalogVersionAsync(database, "1.0.0", 2, catalogVersionsCount: 3);

        var repository = new CompatibilityRepository(database.Options);
        Assert.Equal(2, (await repository.GetEntriesBySteamAppIdAsync(100)).Count);
        Assert.Empty(await repository.GetEntriesBySteamAppIdAsync(200));
        Assert.Empty(await repository.GetEntriesBySteamAppIdAsync(300));

        var thirdRollback = await importer.RollbackToPreviousVersionAsync();
        Assert.False(thirdRollback.Succeeded);
        await AssertCatalogVersionAsync(database, "1.0.0", 2, catalogVersionsCount: 3);
    }

    [Fact]
    public async Task ImportAsync_ReactivatesInactiveVersionWithSameContentAndRejectsChangedContent()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        Assert.True((await importer.ImportAsync(VersionOneJson)).Succeeded);
        Assert.True((await importer.ImportAsync(VersionTwoJson)).Succeeded);
        Assert.Equal("1.0.0", (await importer.RollbackToPreviousVersionAsync()).DatabaseVersion);

        var changedVersionTwo = VersionTwoJson.Replace(
            "\"updated_at\": \"2026-12-25T11:00:00Z\"",
            "\"updated_at\": \"2026-12-27T11:00:00Z\"",
            StringComparison.Ordinal);
        var rejected = await importer.ImportAsync(changedVersionTwo);
        Assert.False(rejected.Succeeded);
        Assert.Contains(
            rejected.Issues,
            issue => issue.Path == "$.database_version"
                && issue.Message.Contains("другим содержимым", StringComparison.OrdinalIgnoreCase));
        await AssertCatalogVersionAsync(database, "1.0.0", 2, catalogVersionsCount: 2);

        var reactivated = await importer.ImportAsync(VersionTwoJson);
        Assert.True(reactivated.Succeeded);
        Assert.Equal("2.0.0", reactivated.DatabaseVersion);
        Assert.Equal(2, reactivated.EntryCount);
        await AssertCatalogVersionAsync(database, "2.0.0", 2, catalogVersionsCount: 2);

        await using (var db = new HubDbContext(database.Options))
        {
            var versions = await db.CatalogVersions.AsNoTracking().OrderBy(version => version.Id).ToListAsync();
            Assert.Equal(versions[0].Id, versions[1].PreviousVersionId);
            Assert.True(versions[1].IsCurrent);
            Assert.False(versions[0].IsCurrent);
        }

        var repository = new CompatibilityRepository(database.Options);
        Assert.Single(await repository.GetEntriesBySteamAppIdAsync(100));
        Assert.Single(await repository.GetEntriesBySteamAppIdAsync(200));

        var rollback = await importer.RollbackToPreviousVersionAsync();
        Assert.True(rollback.Succeeded);
        Assert.Equal("1.0.0", rollback.DatabaseVersion);
        await AssertCatalogVersionAsync(database, "1.0.0", 2, catalogVersionsCount: 2);
    }

    [Fact]
    public async Task ImportAsync_RejectsStaleDocumentAndLeavesCurrentCatalogUntouched()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        Assert.True((await importer.ImportAsync(VersionTwoJson)).Succeeded);

        var stale = await importer.ImportAsync("""
        {
          "schema_version": 1,
          "database_version": "0.9.0",
          "updated_at": "2025-01-01T00:00:00Z",
          "games": []
        }
        """);

        Assert.False(stale.Succeeded);
        Assert.Contains(
            stale.Issues,
            issue => issue.Path == "$.updated_at"
                && issue.Message.Contains("устарел", StringComparison.OrdinalIgnoreCase));
        await AssertCatalogVersionAsync(database, "2.0.0", 2, catalogVersionsCount: 1);
        var repository = new CompatibilityRepository(database.Options);
        Assert.Single(await repository.GetEntriesBySteamAppIdAsync(100));
        Assert.Single(await repository.GetEntriesBySteamAppIdAsync(200));
    }

    [Fact]
    public async Task ImportAsync_InvalidUnicodeEscapeInValueReturnsValidationIssue()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        var unicodeEscape = ((char)92) + "uD800";
        var json = $$"""
        {
          "schema_version": 1,
          "database_version": "1.0.0",
          "updated_at": "2026-12-24T10:00:00Z",
          "games": [
            {
              "steam_app_id": 100,
              "name": "{{unicodeEscape}}",
              "compatibility": [
                {
                  "type": "native",
                  "support_status": "fully_supported",
                  "trust_status": "known",
                  "features": {
                    "playstation_icons": true
                  },
                  "sources": [
                    {
                      "source": "Official notes",
                      "url": "https://example.test/notes"
                    }
                  ]
                }
              ]
            }
          ]
        }
        """;

        var result = await importer.ImportAsync(json);

        Assert.False(result.Succeeded);
        Assert.NotEmpty(result.Issues);
        await AssertCatalogVersionAsync(database, "0", 0, catalogVersionsCount: 0, catalogVersionExpected: false);
    }

    [Fact]
    public async Task ImportAsync_InvalidUnicodeEscapeInPropertyNameReturnsValidationIssue()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        var unicodeEscape = ((char)92) + "uD800";
        var json = $$"""
        {
          "schema_version": 1,
          "database_version": "1.0.0",
          "updated_at": "2026-12-24T10:00:00Z",
          "games": [],
          "{{unicodeEscape}}": true
        }
        """;

        var result = await importer.ImportAsync(json);

        Assert.False(result.Succeeded);
        Assert.NotEmpty(result.Issues);
        await AssertCatalogVersionAsync(database, "0", 0, catalogVersionsCount: 0, catalogVersionExpected: false);
    }

    [Fact]
    public async Task ImportAsync_AcceptsSpecDateOnlyIsoDateAndRejectsNonStrictDates()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());

        var dateOnly = await importer.ImportAsync("""
        {
          "schema_version": 1,
          "database_version": "1.0.0",
          "updated_at": "2026-12-24",
          "games": []
        }
        """);
        Assert.True(dateOnly.Succeeded);
        var repository = new CompatibilityRepository(database.Options);
        var state = await repository.GetCatalogStateAsync();
        Assert.NotNull(state);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero), state.UpdatedAt);

        foreach (var invalidDate in new[] { "10:00", "12/01/2026" })
        {
            var invalid = await importer.ImportAsync($$"""
            {
              "schema_version": 1,
              "database_version": "2.0.0",
              "updated_at": "{{invalidDate}}",
              "games": []
            }
            """);
            Assert.False(invalid.Succeeded);
            Assert.Contains(invalid.Issues, issue => issue.Path == "$.updated_at");
        }

        await AssertCatalogVersionAsync(database, "1.0.0", 0, catalogVersionsCount: 1);
    }

    [Fact]
    public async Task ImportAsync_AcceptsHttpUrlWithSpaceAndStoresItTrimmed()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());

        var result = await importer.ImportAsync("""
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
                  "type": "native_mod",
                  "support_status": "partially_supported",
                  "trust_status": "known",
                  "features": {
                    "adaptive_triggers": true
                  },
                  "sources": [
                    {
                      "source": "Mod page",
                      "url": " https://example.test/My Mod "
                    }
                  ],
                  "mods": [
                    {
                      "id": "spaced-url",
                      "name": "Spaced URL Mod",
                      "description": "Adds adaptive triggers.",
                      "category": "native_mod",
                      "source_url": " https://example.test/My Mod ",
                      "download_url": "https://example.test/files/My Mod.zip",
                      "version": "1.0",
                      "trust_status": "known",
                      "features": {
                        "adaptive_triggers": true
                      }
                    }
                  ]
                }
              ]
            }
          ]
        }
        """);

        Assert.True(
            result.Succeeded,
            string.Join("; ", result.Issues.Select(issue => $"{issue.Path}: {issue.Message}")));
        Assert.Empty(result.Issues);

        var repository = new CompatibilityRepository(database.Options);
        var entry = Assert.Single(await repository.GetEntriesBySteamAppIdAsync(100));
        Assert.Equal("https://example.test/My Mod", Assert.Single(entry.Sources).Url);
        var mod = Assert.Single(entry.Mods);
        Assert.Equal("https://example.test/My Mod", mod.SourceUrl);
        Assert.Equal("https://example.test/files/My Mod.zip", mod.DownloadUrl);
    }

    [Theory]
    [InlineData("https://github.com@evil.example/x")]
    [InlineData("https://example.test/mods/line\nbreak")]
    public async Task ImportAsync_RejectsHttpUrlWithUserInfoOrControlCharacter(string badUrl)
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        var jsonUrl = badUrl.Replace("\n", "\\n", StringComparison.Ordinal);

        var result = await importer.ImportAsync($$"""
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
                  "type": "native_mod",
                  "support_status": "partially_supported",
                  "trust_status": "known",
                  "features": {
                    "adaptive_triggers": true
                  },
                  "sources": [
                    {
                      "source": "Mod page",
                      "url": "{{jsonUrl}}"
                    }
                  ],
                  "mods": [
                    {
                      "id": "bad-url",
                      "name": "Bad URL Mod",
                      "description": "Adds adaptive triggers.",
                      "category": "native_mod",
                      "source_url": "{{jsonUrl}}",
                      "download_url": "https://example.test/files/mod.zip",
                      "version": "1.0",
                      "trust_status": "known",
                      "features": {
                        "adaptive_triggers": true
                      }
                    }
                  ]
                }
              ]
            }
          ]
        }
        """);

        Assert.False(result.Succeeded);
        Assert.Contains(
            result.Issues,
            issue => issue.Path == "$.games[0].compatibility[0].sources[0].url");
        Assert.Contains(
            result.Issues,
            issue => issue.Path == "$.games[0].compatibility[0].mods[0].source_url");
        await AssertCatalogVersionAsync(database, "0", 0, catalogVersionsCount: 0, catalogVersionExpected: false);
    }

    [Fact]
    public async Task ImportAsync_RejectsSourceWithoutUrlOrIdentifier()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());

        var result = await importer.ImportAsync("""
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
                  "features": {
                    "playstation_icons": true
                  },
                  "sources": [
                    {
                      "source": "Unverifiable claim"
                    }
                  ]
                }
              ]
            }
          ]
        }
        """);

        Assert.False(result.Succeeded);
        Assert.Contains(
            result.Issues,
            issue => issue.Path == "$.games[0].compatibility[0].sources[0]");
        await AssertCatalogVersionAsync(database, "0", 0, catalogVersionsCount: 0, catalogVersionExpected: false);
    }

    [Fact]
    public async Task ImportAsync_RejectsVerifiedEntryAndModWithoutRequiredDetails()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());

        var result = await importer.ImportAsync("""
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
                  "type": "native_mod",
                  "support_status": "unknown",
                  "trust_status": "verified",
                  "features": {
                    "playstation_icons": true
                  },
                  "sources": [
                    {
                      "source": "Mod page",
                      "url": "https://example.test/mod"
                    }
                  ],
                  "mods": [
                    {
                      "id": "incomplete-verified-mod",
                      "name": "Incomplete Verified Mod",
                      "category": "native_mod",
                      "source_url": "https://example.test/mod",
                      "version": "1.0.0",
                      "trust_status": "verified"
                    }
                  ]
                }
              ]
            }
          ]
        }
        """);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Issues, issue => issue.Path == "$.games[0].compatibility[0].support_status");
        Assert.Contains(result.Issues, issue => issue.Path == "$.games[0].compatibility[0].limitations");
        Assert.Contains(result.Issues, issue => issue.Path == "$.games[0].compatibility[0].compatibility_confirmed");
        Assert.Contains(result.Issues, issue => issue.Path == "$.games[0].compatibility[0].mods[0].supported_game_versions");
        Assert.Contains(result.Issues, issue => issue.Path == "$.games[0].compatibility[0].mods[0].limitations");
        Assert.Contains(result.Issues, issue => issue.Path == "$.games[0].compatibility[0].mods[0].uninstall_instructions");
        Assert.Contains(result.Issues, issue => issue.Path == "$.games[0].compatibility[0].mods[0].compatibility_confirmed");
        Assert.Contains(result.Issues, issue => issue.Path == "$.games[0].compatibility[0].mods[0].installation_verified");
        await AssertCatalogVersionAsync(database, "0", 0, catalogVersionsCount: 0, catalogVersionExpected: false);
    }

    [Fact]
    public async Task ImportAndRollback_BusyDatabaseReturnFailureInsteadOfThrowing()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        Assert.True((await importer.ImportAsync(VersionOneJson)).Succeeded);
        Assert.True((await importer.ImportAsync(VersionTwoJson)).Succeeded);

        var busyConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = database.DatabasePath,
            Pooling = false,
            DefaultTimeout = 1
        }.ToString();
        var busyOptions = new DbContextOptionsBuilder<HubDbContext>()
            .UseSqlite(busyConnectionString)
            .Options;
        var busyImporter = new CompatibilityCatalogImporter(busyOptions, new InstallScenarioValidator());

        await using var lockConnection = new SqliteConnection(busyConnectionString);
        await lockConnection.OpenAsync();
        await using (var command = lockConnection.CreateCommand())
        {
            command.CommandText = "BEGIN EXCLUSIVE";
            await command.ExecuteNonQueryAsync();
        }

        var importResult = await busyImporter.ImportAsync(VersionThreeJson);
        var rollbackResult = await busyImporter.RollbackToPreviousVersionAsync();

        Assert.False(importResult.Succeeded);
        var importIssue = Assert.Single(importResult.Issues);
        Assert.Equal("$", importIssue.Path);
        Assert.Equal("Не удалось сохранить каталог.", importIssue.Message);
        Assert.DoesNotContain("SQLite", importIssue.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("locked", importIssue.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(importIssue.TechnicalDetails);
        Assert.Contains("SQLite Error 5", importIssue.TechnicalDetails, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("database is locked", importIssue.TechnicalDetails, StringComparison.OrdinalIgnoreCase);

        Assert.False(rollbackResult.Succeeded);
        var rollbackIssue = Assert.Single(rollbackResult.Issues);
        Assert.Equal("$", rollbackIssue.Path);
        Assert.Equal("Не удалось восстановить предыдущую версию каталога.", rollbackIssue.Message);
        Assert.DoesNotContain("SQLite", rollbackIssue.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("locked", rollbackIssue.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(rollbackIssue.TechnicalDetails);
        Assert.Contains("SQLite Error 5", rollbackIssue.TechnicalDetails, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("database is locked", rollbackIssue.TechnicalDetails, StringComparison.OrdinalIgnoreCase);

        await lockConnection.CloseAsync();
        await AssertCatalogVersionAsync(database, "2.0.0", 2, catalogVersionsCount: 2);
    }

    [Fact]
    public async Task RollbackToPreviousVersionAsync_DatabaseFailureRollsBackEntireRollback()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        Assert.True((await importer.ImportAsync(VersionOneJson)).Succeeded);
        Assert.True((await importer.ImportAsync(VersionTwoJson)).Succeeded);

        await using (var db = new HubDbContext(database.Options))
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER fail_mod_insert
                BEFORE INSERT ON Mods
                WHEN NEW.Id = 'game-one-dualsense-mod'
                BEGIN
                    SELECT RAISE(ABORT, 'simulated rollback failure');
                END;
                """);
        }

        var result = await importer.RollbackToPreviousVersionAsync();

        Assert.False(result.Succeeded);
        var failureIssue = Assert.Single(result.Issues);
        Assert.Equal("$", failureIssue.Path);
        Assert.Equal("Не удалось восстановить предыдущую версию каталога.", failureIssue.Message);
        Assert.DoesNotContain("simulated rollback failure", failureIssue.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(failureIssue.TechnicalDetails);
        Assert.Contains("simulated rollback failure", failureIssue.TechnicalDetails, StringComparison.OrdinalIgnoreCase);
        await AssertCatalogVersionAsync(database, "2.0.0", 2, catalogVersionsCount: 2);
        var repository = new CompatibilityRepository(database.Options);
        var gameOneEntry = Assert.Single(await repository.GetEntriesBySteamAppIdAsync(100));
        Assert.Equal(CompatibilityCategory.Native, gameOneEntry.Category);
        Assert.Single(await repository.GetEntriesBySteamAppIdAsync(200));
    }

    [Fact]
    public async Task ImportAsync_VerifiedRequiresExplicitConfirmationsEvenWithEmptyFeatures()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());

        var entryWithoutConfirmation = await importer.ImportAsync("""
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
                  "trust_status": "verified",
                  "compatibility_confirmed": false,
                  "limitations": "Single player only.",
                  "features": {},
                  "sources": [
                    {
                      "source": "Official patch notes",
                      "url": "https://example.test/patch-notes"
                    }
                  ]
                }
              ]
            }
          ]
        }
        """);

        Assert.False(entryWithoutConfirmation.Succeeded);
        Assert.Contains(
            entryWithoutConfirmation.Issues,
            issue => issue.Path == "$.games[0].compatibility[0].compatibility_confirmed");
        await AssertCatalogVersionAsync(database, "0", 0, catalogVersionsCount: 0, catalogVersionExpected: false);

        var verifiedModWithoutConfirmation = await importer.ImportAsync("""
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
                  "type": "steam_input",
                  "support_status": "unknown",
                  "trust_status": "unverified",
                  "features": {},
                  "sources": [
                    {
                      "source": "Community note",
                      "identifier": "note-1"
                    }
                  ],
                  "mods": [
                    {
                      "id": "verified-mod-without-confirmations",
                      "name": "Verified Mod",
                      "category": "native_mod",
                      "source_url": "https://example.test/mod",
                      "version": "1.0.0",
                      "supported_game_versions": "1.0",
                      "trust_status": "verified",
                      "limitations": "No multiplayer.",
                      "uninstall_instructions": "Restore backup.",
                      "features": {}
                    }
                  ]
                }
              ]
            }
          ]
        }
        """);

        Assert.False(verifiedModWithoutConfirmation.Succeeded);
        Assert.Contains(
            verifiedModWithoutConfirmation.Issues,
            issue => issue.Path == "$.games[0].compatibility[0].mods[0].compatibility_confirmed");
        Assert.Contains(
            verifiedModWithoutConfirmation.Issues,
            issue => issue.Path == "$.games[0].compatibility[0].mods[0].installation_verified");
        await AssertCatalogVersionAsync(database, "0", 0, catalogVersionsCount: 0, catalogVersionExpected: false);

        var confirmed = await importer.ImportAsync("""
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
                  "trust_status": "verified",
                  "compatibility_confirmed": true,
                  "limitations": "Single player only.",
                  "features": {},
                  "sources": [
                    {
                      "source": "Official patch notes",
                      "url": "https://example.test/patch-notes"
                    }
                  ]
                }
              ]
            }
          ]
        }
        """);

        Assert.True(confirmed.Succeeded);
        Assert.Equal(1, confirmed.EntryCount);
    }

    [Fact]
    public async Task ImportAsync_DateOnlyUpdatedAtOnSameCalendarDayIsNotStale()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());

        Assert.True((await importer.ImportAsync("""
        {
          "schema_version": 1,
          "database_version": "1.0.0",
          "updated_at": "2026-12-24T10:00:00Z",
          "games": []
        }
        """)).Succeeded);

        foreach (var staleUpdatedAt in new[] { "2026-12-24T09:59:59Z", "2026-12-23" })
        {
            var stale = await importer.ImportAsync($$"""
            {
              "schema_version": 1,
              "database_version": "1.1.0",
              "updated_at": "{{staleUpdatedAt}}",
              "games": []
            }
            """);
            Assert.False(stale.Succeeded);
            Assert.Contains(stale.Issues, issue => issue.Path == "$.updated_at");
        }

        var sameDateOnly = await importer.ImportAsync("""
        {
          "schema_version": 1,
          "database_version": "1.2.0",
          "updated_at": "2026-12-24",
          "games": []
        }
        """);

        Assert.True(sameDateOnly.Succeeded);
        var repository = new CompatibilityRepository(database.Options);
        var state = await repository.GetCatalogStateAsync();
        Assert.NotNull(state);
        Assert.Equal("1.2.0", state.CatalogVersion);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero), state.UpdatedAt);

        var earlierTimeSameDay = await importer.ImportAsync("""
        {
          "schema_version": 1,
          "database_version": "1.3.0",
          "updated_at": "2026-12-24T08:00:00Z",
          "games": []
        }
        """);
        Assert.False(earlierTimeSameDay.Succeeded);
        Assert.Contains(
            earlierTimeSameDay.Issues,
            issue => issue.Path == "$.updated_at"
                && issue.Message.Contains("устарел", StringComparison.OrdinalIgnoreCase));
        await AssertCatalogVersionAsync(database, "1.2.0", 0, catalogVersionsCount: 2);

        var nextDateOnly = await importer.ImportAsync("""
        {
          "schema_version": 1,
          "database_version": "1.4.0",
          "updated_at": "2026-12-25",
          "games": []
        }
        """);
        Assert.True(nextDateOnly.Succeeded);
        await AssertCatalogVersionAsync(database, "1.4.0", 0, catalogVersionsCount: 3);

        var olderDateOnly = await importer.ImportAsync("""
        {
          "schema_version": 1,
          "database_version": "1.5.0",
          "updated_at": "2026-12-23",
          "games": []
        }
        """);
        Assert.False(olderDateOnly.Succeeded);
        Assert.Contains(olderDateOnly.Issues, issue => issue.Path == "$.updated_at");
        await AssertCatalogVersionAsync(database, "1.4.0", 0, catalogVersionsCount: 3);
    }

    [Fact]
    public async Task ImportAsync_FreshnessWatermarkPersistsAcrossRollbackAndReactivation()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        const string timestampedJson = """
        {
          "schema_version": 1,
          "database_version": "1.0.0",
          "updated_at": "2026-12-24T10:00:00Z",
          "games": []
        }
        """;
        const string sameDayDateOnlyJson = """
        {
          "schema_version": 1,
          "database_version": "2.0.0",
          "updated_at": "2026-12-24",
          "games": []
        }
        """;
        var watermark = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);

        Assert.True((await importer.ImportAsync(timestampedJson)).Succeeded);
        Assert.True((await importer.ImportAsync(sameDayDateOnlyJson)).Succeeded);
        await AssertFreshnessWatermarkAsync(database, "2.0.0", watermark);

        var rollback = await importer.RollbackToPreviousVersionAsync();
        Assert.True(rollback.Succeeded);
        Assert.Equal("1.0.0", rollback.DatabaseVersion);
        await AssertCatalogVersionAsync(database, "1.0.0", 0, catalogVersionsCount: 2);
        await AssertFreshnessWatermarkAsync(database, "1.0.0", watermark);

        var staleAfterRollback = await importer.ImportAsync("""
        {
          "schema_version": 1,
          "database_version": "3.0.0",
          "updated_at": "2026-12-24T08:00:00Z",
          "games": []
        }
        """);
        Assert.False(staleAfterRollback.Succeeded);
        Assert.Contains(
            staleAfterRollback.Issues,
            issue => issue.Path == "$.updated_at"
                && issue.Message.Contains("устарел", StringComparison.OrdinalIgnoreCase));

        var reactivated = await importer.ImportAsync(sameDayDateOnlyJson);
        Assert.True(reactivated.Succeeded);
        Assert.Equal("2.0.0", reactivated.DatabaseVersion);
        await AssertCatalogVersionAsync(database, "2.0.0", 0, catalogVersionsCount: 2);
        await AssertFreshnessWatermarkAsync(database, "2.0.0", watermark);

        var staleAfterReactivation = await importer.ImportAsync("""
        {
          "schema_version": 1,
          "database_version": "4.0.0",
          "updated_at": "2026-12-24T08:00:00Z",
          "games": []
        }
        """);
        Assert.False(staleAfterReactivation.Succeeded);
        Assert.Contains(
            staleAfterReactivation.Issues,
            issue => issue.Path == "$.updated_at"
                && issue.Message.Contains("устарел", StringComparison.OrdinalIgnoreCase));
        await AssertCatalogVersionAsync(database, "2.0.0", 0, catalogVersionsCount: 2);
    }

    [Fact]
    public async Task ImportAsync_LiteralLoneSurrogateInCSharpStringReturnsValidationIssue()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        var loneSurrogate = ((char)0xD800).ToString();
        var json = $$"""
        {
          "schema_version": 1,
          "database_version": "1.0.0",
          "updated_at": "2026-12-24T10:00:00Z",
          "games": [
            {
              "steam_app_id": 100,
              "name": "{{loneSurrogate}}",
              "compatibility": []
            }
          ]
        }
        """;

        var result = await importer.ImportAsync(json);

        Assert.False(result.Succeeded);
        Assert.NotEmpty(result.Issues);
        await AssertCatalogVersionAsync(database, "0", 0, catalogVersionsCount: 0, catalogVersionExpected: false);
    }

    [Fact]
    public async Task ImportAsync_ReactivationRewiresHistoryWithoutCyclesAndRollbackReachesAllVersions()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        const string sharedUpdatedAt = "2026-12-24T10:00:00Z";
        var x = VersionOneJson;
        var a = VersionTwoJson.Replace(
            "\"updated_at\": \"2026-12-25T11:00:00Z\"",
            $"\"updated_at\": \"{sharedUpdatedAt}\"",
            StringComparison.Ordinal);
        var b = VersionThreeJson.Replace(
            "\"updated_at\": \"2026-12-26T12:00:00Z\"",
            $"\"updated_at\": \"{sharedUpdatedAt}\"",
            StringComparison.Ordinal);

        Assert.True((await importer.ImportAsync(x)).Succeeded);
        Assert.True((await importer.ImportAsync(a)).Succeeded);
        Assert.True((await importer.ImportAsync(b)).Succeeded);
        Assert.True((await importer.ImportAsync(a)).Succeeded);

        int xId;
        int aId;
        int bId;
        await using (var db = new HubDbContext(database.Options))
        {
            var versions = await db.CatalogVersions.AsNoTracking().OrderBy(version => version.Id).ToListAsync();
            Assert.Equal(3, versions.Count);
            xId = versions[0].Id;
            aId = versions[1].Id;
            bId = versions[2].Id;
            Assert.Equal("1.0.0", versions[0].DatabaseVersion);
            Assert.Equal("2.0.0", versions[1].DatabaseVersion);
            Assert.Equal("3.0.0", versions[2].DatabaseVersion);
            Assert.Null(versions[0].PreviousVersionId);
            Assert.Equal(bId, versions[1].PreviousVersionId);
            Assert.Equal(xId, versions[2].PreviousVersionId);
            Assert.Equal(aId, versions.Single(version => version.IsCurrent).Id);
        }

        var firstRollback = await importer.RollbackToPreviousVersionAsync();
        Assert.True(firstRollback.Succeeded);
        Assert.Equal("3.0.0", firstRollback.DatabaseVersion);
        var repository = new CompatibilityRepository(database.Options);
        Assert.Single(await repository.GetEntriesBySteamAppIdAsync(300));

        var secondRollback = await importer.RollbackToPreviousVersionAsync();
        Assert.True(secondRollback.Succeeded);
        Assert.Equal("1.0.0", secondRollback.DatabaseVersion);
        Assert.Equal(2, (await repository.GetEntriesBySteamAppIdAsync(100)).Count);
        Assert.Empty(await repository.GetEntriesBySteamAppIdAsync(300));

        var thirdRollback = await importer.RollbackToPreviousVersionAsync();
        Assert.False(thirdRollback.Succeeded);
        Assert.Contains(
            thirdRollback.Issues,
            issue => issue.Message.Contains("Предыдущая версия каталога не найдена", StringComparison.OrdinalIgnoreCase));
        await AssertCatalogVersionAsync(database, "1.0.0", 2, catalogVersionsCount: 3);
    }

    [Fact]
    public async Task RollbackToPreviousVersionAsync_RestoresLegacyPayloadWithoutResurrectingNonCompliantVerified()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        const string legacyJson = """
        {
          "schema_version": 1,
          "database_version": "0.9.0",
          "updated_at": "2026-12-24T10:00:00Z",
          "games": [
            {
              "steam_app_id": 100,
              "name": "Legacy Game",
              "compatibility": [
                {
                  "type": "native_mod",
                  "support_status": "partially_supported",
                  "trust_status": "verified",
                  "limitations": "Single player only.",
                  "features": {
                    "playstation_icons": true
                  },
                  "sources": [
                    {
                      "source": "Legacy source without URL or identifier"
                    }
                  ],
                  "mods": [
                    {
                      "id": "legacy-mod",
                      "name": "Legacy Mod",
                      "category": "native_mod",
                      "source_url": "https://example.test/legacy",
                      "version": "1.0.0",
                      "supported_game_versions": "1.0",
                      "trust_status": "verified",
                      "limitations": "No multiplayer.",
                      "uninstall_instructions": "Restore backup.",
                      "features": {}
                    }
                  ]
                }
              ]
            }
          ]
        }
        """;

        var strictImport = await importer.ImportAsync(legacyJson);
        Assert.False(strictImport.Succeeded);
        Assert.Contains(
            strictImport.Issues,
            issue => issue.Path == "$.games[0].compatibility[0].sources[0]");
        Assert.Contains(
            strictImport.Issues,
            issue => issue.Path == "$.games[0].compatibility[0].compatibility_confirmed");

        await using (var db = new HubDbContext(database.Options))
        {
            var legacyVersion = new CatalogVersion
            {
                DatabaseVersion = "0.9.0",
                SchemaVersion = 1,
                UpdatedAt = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero),
                ImportedAt = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero),
                ContentHash = ComputeSha256(legacyJson),
                PayloadJson = legacyJson,
                IsCurrent = false
            };
            db.CatalogVersions.Add(legacyVersion);
            await db.SaveChangesAsync();

            db.CatalogVersions.Add(new CatalogVersion
            {
                DatabaseVersion = "2.0.0",
                SchemaVersion = 1,
                UpdatedAt = new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.Zero),
                ImportedAt = new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.Zero),
                ContentHash = ComputeSha256(VersionTwoJson),
                PayloadJson = VersionTwoJson,
                IsCurrent = true,
                PreviousVersionId = legacyVersion.Id
            });
            await db.SaveChangesAsync();
        }

        var rollback = await importer.RollbackToPreviousVersionAsync();

        Assert.True(rollback.Succeeded);
        Assert.Equal("0.9.0", rollback.DatabaseVersion);
        Assert.Equal(1, rollback.EntryCount);

        var repository = new CompatibilityRepository(database.Options);
        var entry = Assert.Single(await repository.GetEntriesBySteamAppIdAsync(100));
        Assert.Equal(CompatibilityTrustStatus.Unverified, entry.TrustStatus);
        var source = Assert.Single(entry.Sources);
        Assert.Equal("Legacy source without URL or identifier", source.Source);
        var mod = Assert.Single(entry.Mods);
        Assert.Equal("legacy-mod", mod.Id);
        Assert.Equal(CompatibilityTrustStatus.Unverified, mod.TrustStatus);
        await AssertCatalogVersionAsync(database, "0.9.0", 1, catalogVersionsCount: 2);
    }

    [Fact]
    public async Task RollbackToPreviousVersionAsync_RejectsLegacyTimeOnlyDateInsteadOfUsingToday()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        const string legacyTimeOnlyJson = """
        {
          "schema_version": 1,
          "database_version": "0.8.0",
          "updated_at": "10:00",
          "games": []
        }
        """;
        Assert.True((await importer.ImportAsync(VersionTwoJson)).Succeeded);

        await using (var db = new HubDbContext(database.Options))
        {
            var legacyVersion = new CatalogVersion
            {
                DatabaseVersion = "0.8.0",
                SchemaVersion = 1,
                UpdatedAt = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero),
                ImportedAt = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero),
                ContentHash = ComputeSha256(legacyTimeOnlyJson),
                PayloadJson = legacyTimeOnlyJson,
                IsCurrent = false
            };
            db.CatalogVersions.Add(legacyVersion);
            await db.SaveChangesAsync();

            var currentVersion = await db.CatalogVersions.SingleAsync(version => version.IsCurrent);
            currentVersion.PreviousVersionId = legacyVersion.Id;
            await db.SaveChangesAsync();
        }

        var rollback = await importer.RollbackToPreviousVersionAsync();

        Assert.False(rollback.Succeeded);
        Assert.Contains(rollback.Issues, issue => issue.Path == "$.updated_at");
        await AssertCatalogVersionAsync(database, "2.0.0", 2, catalogVersionsCount: 2);
        var repository = new CompatibilityRepository(database.Options);
        var state = await repository.GetCatalogStateAsync();
        Assert.NotNull(state);
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.Zero), state.UpdatedAt);
    }

    [Fact]
    public async Task RollbackToPreviousVersionAsync_RestoresDateOnlyOldDateLiterally()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
        const string legacyDateOnlyJson = """
        {
          "schema_version": 1,
          "database_version": "0.7.0",
          "updated_at": "2020-01-02",
          "games": []
        }
        """;

        await using (var db = new HubDbContext(database.Options))
        {
            var legacyVersion = new CatalogVersion
            {
                DatabaseVersion = "0.7.0",
                SchemaVersion = 1,
                UpdatedAt = new DateTimeOffset(2020, 1, 2, 0, 0, 0, TimeSpan.Zero),
                ImportedAt = new DateTimeOffset(2020, 1, 2, 0, 0, 0, TimeSpan.Zero),
                ContentHash = ComputeSha256(legacyDateOnlyJson),
                PayloadJson = legacyDateOnlyJson,
                IsCurrent = false
            };
            db.CatalogVersions.Add(legacyVersion);
            await db.SaveChangesAsync();

            db.CatalogVersions.Add(new CatalogVersion
            {
                DatabaseVersion = "2.0.0",
                SchemaVersion = 1,
                UpdatedAt = new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.Zero),
                ImportedAt = new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.Zero),
                ContentHash = ComputeSha256(VersionTwoJson),
                PayloadJson = VersionTwoJson,
                IsCurrent = true,
                PreviousVersionId = legacyVersion.Id
            });
            await db.SaveChangesAsync();
        }

        var rollback = await importer.RollbackToPreviousVersionAsync();

        Assert.True(rollback.Succeeded);
        Assert.Equal("0.7.0", rollback.DatabaseVersion);
        var repository = new CompatibilityRepository(database.Options);
        var state = await repository.GetCatalogStateAsync();
        Assert.NotNull(state);
        Assert.Equal(new DateTimeOffset(2020, 1, 2, 0, 0, 0, TimeSpan.Zero), state.UpdatedAt);
        Assert.NotEqual(
            DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime),
            DateOnly.FromDateTime(state.UpdatedAt!.Value.UtcDateTime));
        await AssertCatalogVersionAsync(database, "0.7.0", 0, catalogVersionsCount: 2);
    }

    private static string ComputeSha256(string content)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static Game CreateGame(int appId, string name) => new()
    {
        SteamAppId = appId,
        Name = name,
        InstallPath = $@"C:\Games\{name}",
        InstalledVersion = "1",
        DiscoverySource = "Steam",
        LastScannedAt = DateTimeOffset.UtcNow
    };

    private static async Task AssertFreshnessWatermarkAsync(
        TestDatabase database,
        string version,
        DateTimeOffset expected)
    {
        await using var db = new HubDbContext(database.Options);
        var current = await db.CatalogVersions.AsNoTracking().SingleAsync(item => item.IsCurrent);
        Assert.Equal(version, current.DatabaseVersion);
        Assert.Equal(expected, current.FreshnessWatermark);
    }

    private static async Task AssertCatalogVersionAsync(
        TestDatabase database,
        string version,
        int entryCount,
        int catalogVersionsCount = 1,
        bool catalogVersionExpected = true)
    {
        var repository = new CompatibilityRepository(database.Options);
        var state = await repository.GetCatalogStateAsync();
        Assert.NotNull(state);
        if (!catalogVersionExpected)
        {
            Assert.Null(state.CatalogVersion);
            Assert.Null(state.UpdatedAt);
            Assert.Equal(entryCount, state.EntryCount);
            Assert.Empty(await repository.GetAllAsync());
            await using var emptyDb = new HubDbContext(database.Options);
            Assert.Equal(catalogVersionsCount, await emptyDb.CatalogVersions.CountAsync());
            return;
        }

        Assert.Equal(version, state.CatalogVersion);
        Assert.Equal(entryCount, state.EntryCount);
        Assert.Equal(entryCount, (await repository.GetAllAsync()).Count);

        await using var db = new HubDbContext(database.Options);
        Assert.Equal(catalogVersionsCount, await db.CatalogVersions.CountAsync());
        Assert.Equal(version, (await db.CatalogVersions.SingleAsync(item => item.IsCurrent)).DatabaseVersion);
    }
}

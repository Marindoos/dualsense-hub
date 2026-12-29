using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using DualSenseHub.Core.Models;
using DualSenseHub.Database;
using DualSenseHub.ModInstaller;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DualSenseHub.Database.Tests;

public sealed class InstallScenarioCatalogTests
{
    [Fact]
    public async Task ImportAsync_V2CatalogStoresScenariosBoundToExactModVersion()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        var scenariosJson = "[" + ScenarioJson(scenarioId: "game-one-mod-1.2.0") + ","
            + ScenarioJson(scenarioId: "game-one-mod-1.1.0", modVersion: "1.1.0") + "]";
        var catalogJson = BuildV2Catalog(scenariosJson: scenariosJson);

        var result = await importer.ImportAsync(catalogJson);

        Assert.True(result.Succeeded, FormatIssues(result.Issues));
        Assert.Equal("2.0.0", result.DatabaseVersion);
        Assert.Equal(1, result.EntryCount);
        Assert.Empty(result.Issues);

        await using (var db = new HubDbContext(database.Options))
        {
            var catalogVersion = await db.CatalogVersions.AsNoTracking().SingleAsync();
            Assert.Equal("2.0.0", catalogVersion.DatabaseVersion);
            Assert.Equal(2, catalogVersion.SchemaVersion);
            Assert.Equal(catalogJson, catalogVersion.PayloadJson);

            var stored = await db.ModInstallScenarios
                .AsNoTracking()
                .OrderBy(scenario => scenario.ModVersion)
                .ToListAsync();
            Assert.Equal(2, stored.Count);
            var current = Assert.Single(
                stored,
                scenario => scenario.ModVersion == "1.2.0");
            Assert.Equal("game-one-mod", current.ModId);
            Assert.Equal("game-one-mod-1.2.0", current.ScenarioId);
            Assert.Contains("\"operation\": \"copy_file\"", current.ScenarioJson, StringComparison.Ordinal);
            var historical = Assert.Single(
                stored,
                scenario => scenario.ModVersion == "1.1.0");
            Assert.Equal("game-one-mod", historical.ModId);
            Assert.Equal("game-one-mod-1.1.0", historical.ScenarioId);
        }

        var repository = new CompatibilityRepository(database.Options);
        var entry = Assert.Single(await repository.GetEntriesBySteamAppIdAsync(100));
        var mod = Assert.Single(entry.Mods);
        Assert.Empty(mod.InstallScenarios);

        var scenarioCatalog = CreateScenarioCatalog(database);
        var currentLookup = await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.2.0");
        Assert.Equal(InstallScenarioLookupStatus.Found, currentLookup.Status);
        Assert.Empty(currentLookup.Issues);
        var currentScenario = Assert.IsType<InstallScenario>(currentLookup.Scenario);
        Assert.Equal("game-one-mod-1.2.0", currentScenario.ScenarioId);
        Assert.Equal("game-one-mod", currentScenario.ModId);
        Assert.Equal("1.2.0", currentScenario.ModVersion);
        var action = Assert.Single(currentScenario.Actions);
        Assert.Equal("copy-dinput8", action.ActionId);
        Assert.Equal(InstallScenarioOperation.CopyFile, action.Operation);
        Assert.Equal("payload/dinput8.dll", action.SourcePath);
        Assert.Equal("Binaries/Win64/dinput8.dll", action.TargetPath);
        Assert.Equal(InstallScenarioBackupPolicy.IfExists, action.BackupPolicy);

        var historicalLookup = await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.1.0");
        Assert.Equal(InstallScenarioLookupStatus.Found, historicalLookup.Status);
        Assert.Equal("game-one-mod-1.1.0", historicalLookup.Scenario!.ScenarioId);

        var missingVersion = await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.0.0");
        Assert.Equal(InstallScenarioLookupStatus.NotFound, missingVersion.Status);
        Assert.Null(missingVersion.Scenario);
        Assert.Empty(missingVersion.Issues);

        var missingMod = await scenarioCatalog.GetInstallScenarioAsync("other-mod", "1.2.0");
        Assert.Equal(InstallScenarioLookupStatus.NotFound, missingMod.Status);

        var wrongCase = await scenarioCatalog.GetInstallScenarioAsync("GAME-ONE-MOD", "1.2.0");
        Assert.Equal(InstallScenarioLookupStatus.NotFound, wrongCase.Status);
    }

    [Fact]
    public async Task ImportAsync_V1RejectsInstallScenariosFieldAndStillAcceptsV1WithoutScenarios()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);

        var validV1 = await importer.ImportAsync(BuildV1Catalog());
        Assert.True(validV1.Succeeded, FormatIssues(validV1.Issues));

        var withScenarios = BuildV1Catalog(
            databaseVersion: "1.1.0",
            updatedAt: "2026-12-25T10:00:00Z",
            extraModProperties: ",\n              \"install_scenarios\": [" + ScenarioJson() + "]");
        var rejected = await importer.ImportAsync(withScenarios);

        Assert.False(rejected.Succeeded);
        Assert.Contains(
            rejected.Issues,
            issue => issue.Path == "$.games[0].compatibility[0].mods[0].install_scenarios"
                && issue.Message.Contains("Неизвестное поле", StringComparison.OrdinalIgnoreCase));
        await AssertCatalogStateAsync(database, "1.0.0", expectedCatalogVersions: 1, expectedEntries: 1);
        await using var db = new HubDbContext(database.Options);
        Assert.Equal(0, await db.ModInstallScenarios.CountAsync());
    }

    [Fact]
    public async Task ImportAsync_V2RejectsMismatchedModIdAndUnknownModVersion()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);

        var wrongModId = await importer.ImportAsync(BuildV2Catalog(
            scenariosJson: "[" + ScenarioJson(modId: "other-mod") + "]"));
        Assert.False(wrongModId.Succeeded);
        Assert.Contains(
            wrongModId.Issues,
            issue => issue.Path
                    == "$.games[0].compatibility[0].mods[0].install_scenarios[0].mod_id"
                && issue.Message.Contains("не совпадает", StringComparison.OrdinalIgnoreCase));

        var unknownVersion = await importer.ImportAsync(BuildV2Catalog(
            scenariosJson: "[" + ScenarioJson(modVersion: "9.9.9") + "]"));
        Assert.False(unknownVersion.Succeeded);
        Assert.Contains(
            unknownVersion.Issues,
            issue => issue.Path
                    == "$.games[0].compatibility[0].mods[0].install_scenarios[0].mod_version"
                && issue.Message.Contains("не указана", StringComparison.OrdinalIgnoreCase));

        await AssertCatalogStateAsync(database, "0", expectedCatalogVersions: 0, expectedEntries: 0);
    }

    [Fact]
    public async Task ImportAsync_V2RejectsDuplicateScenarioIdsAndDuplicateVersionBindings()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);

        var duplicateScenarioId = "[" + ScenarioJson(scenarioId: "duplicate") + ","
            + ScenarioJson(scenarioId: "duplicate", modVersion: "1.1.0") + "]";
        var duplicateIdResult = await importer.ImportAsync(BuildV2Catalog(scenariosJson: duplicateScenarioId));
        Assert.False(duplicateIdResult.Succeeded);
        Assert.Contains(
            duplicateIdResult.Issues,
            issue => issue.Path
                    == "$.games[0].compatibility[0].mods[0].install_scenarios[1].scenario_id"
                && issue.Message.Contains("уже указан", StringComparison.OrdinalIgnoreCase));

        var duplicateBinding = "[" + ScenarioJson(scenarioId: "scenario-a") + ","
            + ScenarioJson(scenarioId: "scenario-b") + "]";
        var duplicateBindingResult = await importer.ImportAsync(
            BuildV2Catalog(scenariosJson: duplicateBinding));
        Assert.False(duplicateBindingResult.Succeeded);
        Assert.Contains(
            duplicateBindingResult.Issues,
            issue => issue.Path
                    == "$.games[0].compatibility[0].mods[0].install_scenarios[1].mod_version"
                && issue.Message.Contains("уже имеет сценарий", StringComparison.OrdinalIgnoreCase));

        await AssertCatalogStateAsync(database, "0", expectedCatalogVersions: 0, expectedEntries: 0);
    }

    [Fact]
    public async Task ImportAsync_V2RejectsInvalidNestedScenariosAndMapsIssuePaths()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        const string scenarioPath = "$.games[0].compatibility[0].mods[0].install_scenarios[0]";

        var forbiddenOperation = await importer.ImportAsync(BuildV2Catalog(
            scenariosJson: "[" + ScenarioJson(operation: "execute") + "]"));
        Assert.False(forbiddenOperation.Succeeded);
        Assert.Contains(
            forbiddenOperation.Issues,
            issue => issue.Path == $"{scenarioPath}.actions[0].operation"
                && issue.Message.Contains("Неизвестная операция", StringComparison.OrdinalIgnoreCase));

        var forbiddenField = await importer.ImportAsync(BuildV2Catalog(
            scenariosJson: "[" + ScenarioJson(extraActionProperty: "\"command\": \"calc.exe\"") + "]"));
        Assert.False(forbiddenField.Succeeded);
        Assert.Contains(
            forbiddenField.Issues,
            issue => issue.Path == $"{scenarioPath}.actions[0].command"
                && issue.Message.Contains("Неизвестное поле", StringComparison.OrdinalIgnoreCase));

        var traversalTarget = await importer.ImportAsync(BuildV2Catalog(
            scenariosJson: "[" + ScenarioJson(target: "../dinput8.dll") + "]"));
        Assert.False(traversalTarget.Succeeded);
        Assert.Contains(
            traversalTarget.Issues,
            issue => issue.Path == $"{scenarioPath}.actions[0].target");

        var wrongScenarioSchema = await importer.ImportAsync(BuildV2Catalog(
            scenariosJson: "[" + ScenarioJson(scenarioSchemaVersion: 2) + "]"));
        Assert.False(wrongScenarioSchema.Succeeded);
        Assert.Contains(
            wrongScenarioSchema.Issues,
            issue => issue.Path == $"{scenarioPath}.schema_version");

        await AssertCatalogStateAsync(database, "0", expectedCatalogVersions: 0, expectedEntries: 0);
    }

    [Fact]
    public async Task ImportAsync_V2RejectsMalformedInstallScenariosShapeAndUnknownModFields()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        const string scenariosPath = "$.games[0].compatibility[0].mods[0].install_scenarios";

        var notArray = await importer.ImportAsync(BuildV2Catalog(scenariosJson: "{}"));
        Assert.False(notArray.Succeeded);
        Assert.Contains(notArray.Issues, issue => issue.Path == scenariosPath);

        var notObject = await importer.ImportAsync(BuildV2Catalog(scenariosJson: "[42]"));
        Assert.False(notObject.Succeeded);
        Assert.Contains(notObject.Issues, issue => issue.Path == $"{scenariosPath}[0]");

        var unknownField = await importer.ImportAsync(BuildV2Catalog(
            extraModProperties: ",\n              \"command\": \"run.exe\""));
        Assert.False(unknownField.Succeeded);
        Assert.Contains(
            unknownField.Issues,
            issue => issue.Path == "$.games[0].compatibility[0].mods[0].command"
                && issue.Message.Contains("Неизвестное поле", StringComparison.OrdinalIgnoreCase));

        await AssertCatalogStateAsync(database, "0", expectedCatalogVersions: 0, expectedEntries: 0);
    }

    [Fact]
    public async Task InstallScenarioCatalog_RevalidatesStoredScenarioJsonOnRead()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        Assert.True((await importer.ImportAsync(BuildV2Catalog())).Succeeded);

        await using (var db = new HubDbContext(database.Options))
        {
            var stored = await db.ModInstallScenarios.SingleAsync();
            stored.ScenarioJson = stored.ScenarioJson.Replace(
                "\"operation\": \"copy_file\"",
                "\"operation\": \"execute\"",
                StringComparison.Ordinal);
            await db.SaveChangesAsync();
        }

        var scenarioCatalog = CreateScenarioCatalog(database);
        var result = await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.2.0");

        Assert.Equal(InstallScenarioLookupStatus.Invalid, result.Status);
        Assert.Null(result.Scenario);
        Assert.Contains(
            result.Issues,
            issue => issue.Path == "$.actions[0].operation"
                && issue.Message.Contains("Неизвестная операция", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task InstallScenarioCatalog_RejectsInvalidStoredJson()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        Assert.True((await importer.ImportAsync(BuildV2Catalog())).Succeeded);

        await using (var db = new HubDbContext(database.Options))
        {
            var stored = await db.ModInstallScenarios.SingleAsync();
            stored.ScenarioJson = "{ not valid json";
            await db.SaveChangesAsync();
        }

        var scenarioCatalog = CreateScenarioCatalog(database);
        var result = await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.2.0");

        Assert.Equal(InstallScenarioLookupStatus.Invalid, result.Status);
        Assert.Null(result.Scenario);
        Assert.Contains(
            result.Issues,
            issue => issue.Path == "$"
                && issue.Message.Contains("Некорректный JSON", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task InstallScenarioCatalog_RejectsStoredScenarioBindingMismatch()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        Assert.True((await importer.ImportAsync(BuildV2Catalog())).Succeeded);

        await using (var db = new HubDbContext(database.Options))
        {
            var stored = await db.ModInstallScenarios.SingleAsync();
            stored.ScenarioJson = stored.ScenarioJson.Replace(
                "\"mod_id\": \"game-one-mod\"",
                "\"mod_id\": \"other-mod\"",
                StringComparison.Ordinal);
            await db.SaveChangesAsync();
        }

        var scenarioCatalog = CreateScenarioCatalog(database);
        var result = await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.2.0");

        Assert.Equal(InstallScenarioLookupStatus.Invalid, result.Status);
        Assert.Null(result.Scenario);
        Assert.Contains(result.Issues, issue => issue.Path == "$.mod_id");

        await using (var db = new HubDbContext(database.Options))
        {
            var stored = await db.ModInstallScenarios.SingleAsync();
            stored.ScenarioJson = ScenarioJson();
            await db.SaveChangesAsync();
        }

        await using (var db = new HubDbContext(database.Options))
        {
            var stored = await db.ModInstallScenarios.SingleAsync();
            stored.ScenarioJson = stored.ScenarioJson.Replace(
                "\"mod_version\": \"1.2.0\"",
                "\"mod_version\": \"1.1.0\"",
                StringComparison.Ordinal);
            await db.SaveChangesAsync();
        }

        var wrongVersion = await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.2.0");
        Assert.Equal(InstallScenarioLookupStatus.Invalid, wrongVersion.Status);
        Assert.Null(wrongVersion.Scenario);
        Assert.Contains(wrongVersion.Issues, issue => issue.Path == "$.mod_version");
    }

    [Fact]
    public async Task InstallScenarioCatalog_RejectsTamperedRowMetadataAndRemovedCatalogVersion()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        Assert.True((await importer.ImportAsync(BuildV2Catalog())).Succeeded);
        var scenarioCatalog = CreateScenarioCatalog(database);

        await using (var db = new HubDbContext(database.Options))
        {
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE "ModInstallScenarios"
                SET "ScenarioId" = 'tampered-scenario-id'
                WHERE "ModId" = 'game-one-mod' AND "ModVersion" = '1.2.0';
                """);
        }

        var tamperedId = await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.2.0");
        Assert.Equal(InstallScenarioLookupStatus.Invalid, tamperedId.Status);
        Assert.Contains(tamperedId.Issues, issue => issue.Path == "$.scenario_id");

        await using (var db = new HubDbContext(database.Options))
        {
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE "ModInstallScenarios"
                SET "ScenarioId" = 'game-one-mod-1.2.0',
                    "ModVersion" = '1.1.0'
                WHERE "ModId" = 'game-one-mod' AND "ModVersion" = '1.2.0';
                """);
        }

        var tamperedVersion = await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.1.0");
        Assert.Equal(InstallScenarioLookupStatus.Invalid, tamperedVersion.Status);
        Assert.Contains(tamperedVersion.Issues, issue => issue.Path == "$.mod_version");

        await using (var db = new HubDbContext(database.Options))
        {
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE "ModInstallScenarios"
                SET "ModVersion" = '1.2.0'
                WHERE "ModId" = 'game-one-mod' AND "ModVersion" = '1.1.0';
                UPDATE "Mods"
                SET "Version" = '1.3.0'
                WHERE "Id" = 'game-one-mod';
                DELETE FROM "ModVersions" WHERE "ModId" = 'game-one-mod';
                """);
        }

        var removedVersion = await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.2.0");
        Assert.Equal(InstallScenarioLookupStatus.Invalid, removedVersion.Status);
        Assert.Contains(removedVersion.Issues, issue => issue.Path == "$.mod_version");
    }

    [Fact]
    public async Task InstallScenarioCatalog_RejectsOversizedStoredScenarioJson()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        Assert.True((await importer.ImportAsync(BuildV2Catalog())).Succeeded);

        await using (var db = new HubDbContext(database.Options))
        {
            var stored = await db.ModInstallScenarios.SingleAsync();
            stored.ScenarioJson = new string(' ', InstallScenarioContract.MaxDocumentBytes + 1);
            await db.SaveChangesAsync();
        }

        var scenarioCatalog = CreateScenarioCatalog(database);
        var result = await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.2.0");

        Assert.Equal(InstallScenarioLookupStatus.Invalid, result.Status);
        Assert.Null(result.Scenario);
        Assert.Contains(
            result.Issues,
            issue => issue.Path == "$"
                && issue.Message.Contains("1 МиБ", StringComparison.Ordinal)
                && !issue.Message.Contains("Некорректный JSON", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InstallScenarioCatalog_DoesNotReadScenarioFilesFromDisk()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var directory = Path.GetDirectoryName(database.DatabasePath)!;
        await File.WriteAllTextAsync(
            Path.Combine(directory, "scenario.json"),
            ScenarioJson(scenarioId: "file-scenario"));
        var importer = CreateImporter(database);
        Assert.True((await importer.ImportAsync(BuildV2Catalog(includeScenarios: false))).Succeeded);

        var scenarioCatalog = CreateScenarioCatalog(database);
        var result = await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.2.0");

        Assert.Equal(InstallScenarioLookupStatus.NotFound, result.Status);
        Assert.Null(result.Scenario);
    }

    [Fact]
    public async Task RollbackToPreviousVersionAsync_RestoresScenariosFromStoredPayloads()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        var v1Json = BuildV1Catalog();
        var v2Json = BuildV2Catalog();
        var v3Json = BuildV2Catalog(
            databaseVersion: "3.0.0",
            updatedAt: "2026-12-26T11:00:00Z",
            includeScenarios: false);
        var scenarioCatalog = CreateScenarioCatalog(database);

        Assert.True((await importer.ImportAsync(v1Json)).Succeeded);
        Assert.True((await importer.ImportAsync(v2Json)).Succeeded);
        Assert.Equal(
            InstallScenarioLookupStatus.Found,
            (await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.2.0")).Status);

        var rollbackToV1 = await importer.RollbackToPreviousVersionAsync();
        Assert.True(rollbackToV1.Succeeded, FormatIssues(rollbackToV1.Issues));
        Assert.Equal("1.0.0", rollbackToV1.DatabaseVersion);
        Assert.Equal(
            InstallScenarioLookupStatus.NotFound,
            (await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.2.0")).Status);

        await using (var db = new HubDbContext(database.Options))
        {
            Assert.Equal(0, await db.ModInstallScenarios.CountAsync());
            var versions = await db.CatalogVersions.AsNoTracking().OrderBy(version => version.Id).ToListAsync();
            Assert.Equal(2, versions.Count);
            Assert.True(versions[0].IsCurrent);
            Assert.Equal(1, versions[0].SchemaVersion);
            Assert.Equal(v1Json, versions[0].PayloadJson);
            Assert.Equal(2, versions[1].SchemaVersion);
            Assert.Equal(v2Json, versions[1].PayloadJson);
        }

        Assert.True((await importer.ImportAsync(v2Json)).Succeeded);
        Assert.Equal(
            InstallScenarioLookupStatus.Found,
            (await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.2.0")).Status);
        Assert.True((await importer.ImportAsync(v3Json)).Succeeded);
        Assert.Equal(
            InstallScenarioLookupStatus.NotFound,
            (await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.2.0")).Status);

        var rollbackToV2 = await importer.RollbackToPreviousVersionAsync();
        Assert.True(rollbackToV2.Succeeded, FormatIssues(rollbackToV2.Issues));
        Assert.Equal("2.0.0", rollbackToV2.DatabaseVersion);
        Assert.Equal(
            InstallScenarioLookupStatus.Found,
            (await scenarioCatalog.GetInstallScenarioAsync("game-one-mod", "1.2.0")).Status);
        await AssertCatalogStateAsync(database, "2.0.0", expectedCatalogVersions: 3, expectedEntries: 1);
        await using (var db = new HubDbContext(database.Options))
        {
            Assert.Equal(1, await db.ModInstallScenarios.CountAsync());
        }
    }

    [Fact]
    public async Task ImportAsync_V2FailureWhileStoringScenarioRollsBackWholeCatalogUpdate()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        Assert.True((await importer.ImportAsync(BuildV1Catalog())).Succeeded);

        await using (var db = new HubDbContext(database.Options))
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER fail_scenario_insert
                BEFORE INSERT ON ModInstallScenarios
                WHEN NEW.ScenarioId = 'game-one-mod-1.2.0'
                BEGIN
                    SELECT RAISE(ABORT, 'simulated scenario failure');
                END;
                """);
        }

        var result = await importer.ImportAsync(BuildV2Catalog());

        Assert.False(result.Succeeded);
        var issue = Assert.Single(result.Issues);
        Assert.Equal("$", issue.Path);
        Assert.Equal("Не удалось сохранить каталог.", issue.Message);
        Assert.DoesNotContain("simulated scenario failure", issue.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("simulated scenario failure", issue.TechnicalDetails, StringComparison.OrdinalIgnoreCase);
        await AssertCatalogStateAsync(database, "1.0.0", expectedCatalogVersions: 1, expectedEntries: 1);
        await using (var db = new HubDbContext(database.Options))
        {
            Assert.Equal(0, await db.ModInstallScenarios.CountAsync());
        }
    }

    [Fact]
    public async Task ImportAsync_AcceptsCatalogExactlyAtSixteenMebibytesAndRejectsOneByteAbove()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        var maxBytes = CompatibilityCatalogContract.MaxImportDocumentBytes;
        var minimal = BuildV1Catalog();
        var paddingLength = maxBytes - Encoding.UTF8.GetByteCount(minimal);
        var exactLimit = minimal + new string(' ', paddingLength);
        Assert.Equal(maxBytes, Encoding.UTF8.GetByteCount(exactLimit));

        var accepted = await importer.ImportAsync(exactLimit);

        Assert.True(accepted.Succeeded, FormatIssues(accepted.Issues));
        Assert.Equal("1.0.0", accepted.DatabaseVersion);

        var minimalNext = BuildV1Catalog(
            databaseVersion: "2.0.0",
            updatedAt: "2026-12-25T10:00:00Z");
        var overLimitPadding = maxBytes - Encoding.UTF8.GetByteCount(minimalNext) + 1;
        var overLimit = minimalNext + new string(' ', overLimitPadding);
        Assert.Equal(maxBytes + 1, Encoding.UTF8.GetByteCount(overLimit));

        var rejected = await importer.ImportAsync(overLimit);

        Assert.False(rejected.Succeeded);
        Assert.Contains(
            rejected.Issues,
            issue => issue.Path == "$"
                && issue.Message.Contains("16 МиБ", StringComparison.Ordinal)
                && issue.Message.Contains(maxBytes.ToString(), StringComparison.Ordinal)
                && !issue.Message.Contains("Некорректный JSON", StringComparison.Ordinal));
        await AssertCatalogStateAsync(database, "1.0.0", expectedCatalogVersions: 1, expectedEntries: 1);

        var invalidOverLimit = await importer.ImportAsync(new string('x', maxBytes + 1));
        Assert.False(invalidOverLimit.Succeeded);
        Assert.Contains(
            invalidOverLimit.Issues,
            issue => issue.Path == "$"
                && issue.Message.Contains("16 МиБ", StringComparison.Ordinal)
                && !issue.Message.Contains("Некорректный JSON", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ImportAsync_MeasuresCatalogLimitInUtf8BytesNotCharacters()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        var maxBytes = CompatibilityCatalogContract.MaxImportDocumentBytes;
        var json = new string('ж', (maxBytes / 2) + 1);

        Assert.True(json.Length < maxBytes);
        Assert.True(Encoding.UTF8.GetByteCount(json) > maxBytes);

        var result = await importer.ImportAsync(json);

        Assert.False(result.Succeeded);
        Assert.Contains(
            result.Issues,
            issue => issue.Path == "$"
                && issue.Message.Contains("16 МиБ", StringComparison.Ordinal));
        await AssertCatalogStateAsync(database, "0", expectedCatalogVersions: 0, expectedEntries: 0);
    }

    [Fact]
    public async Task RollbackToPreviousVersionAsync_RestoresStoredV1PayloadLargerThanOneMebibyte()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var largeContent = BuildLargeV1Catalog(gameCount: 2000);
        var largeContentBytes = Encoding.UTF8.GetByteCount(largeContent);
        Assert.True(largeContentBytes > InstallScenarioContract.MaxDocumentBytes);
        var paddingLength = CompatibilityCatalogContract.MaxImportDocumentBytes
            - largeContentBytes
            + 1;
        var largeV1 = largeContent + new string(' ', paddingLength);
        Assert.Equal(
            CompatibilityCatalogContract.MaxImportDocumentBytes + 1,
            Encoding.UTF8.GetByteCount(largeV1));
        var oldUpdatedAt = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        await using (var db = new HubDbContext(database.Options))
        {
            db.CatalogVersions.Add(new CatalogVersion
            {
                DatabaseVersion = "1.0.0",
                SchemaVersion = 1,
                UpdatedAt = oldUpdatedAt,
                FreshnessWatermark = oldUpdatedAt,
                ImportedAt = oldUpdatedAt,
                ContentHash = ComputeSha256(largeV1),
                PayloadJson = largeV1,
                IsCurrent = true
            });
            await db.SaveChangesAsync();
        }

        var importer = CreateImporter(database);
        var smallerNext = BuildV1Catalog(
            databaseVersion: "2.0.0",
            updatedAt: "2026-12-25T10:00:00Z");
        var imported = await importer.ImportAsync(smallerNext);

        Assert.True(imported.Succeeded, FormatIssues(imported.Issues));
        Assert.Equal(1, imported.EntryCount);
        await AssertCatalogStateAsync(database, "2.0.0", expectedCatalogVersions: 2, expectedEntries: 1);

        var rollback = await importer.RollbackToPreviousVersionAsync();

        Assert.True(rollback.Succeeded, FormatIssues(rollback.Issues));
        Assert.Equal("1.0.0", rollback.DatabaseVersion);
        Assert.Equal(2000, rollback.EntryCount);
        await AssertCatalogStateAsync(database, "1.0.0", expectedCatalogVersions: 2, expectedEntries: 2000);
        var repository = new CompatibilityRepository(database.Options);
        var entries = await repository.GetAllAsync();
        Assert.Equal(2000, entries.Count);
        Assert.Equal(2000, entries.Select(entry => entry.SteamAppId).Distinct().Count());
        Assert.Contains(
            entries,
            entry => entry.SteamAppId == 1000 && entry.GameName == "Large Game 0");
        Assert.Contains(
            entries,
            entry => entry.SteamAppId == 2999 && entry.GameName == "Large Game 1999");
        await using (var db = new HubDbContext(database.Options))
        {
            var versions = await db.CatalogVersions.AsNoTracking().OrderBy(version => version.Id).ToListAsync();
            Assert.Equal(2, versions.Count);
            Assert.Equal(largeV1, versions[0].PayloadJson);
            Assert.Equal(ComputeSha256(largeV1), versions[0].ContentHash);
            Assert.True(versions[0].IsCurrent);
            Assert.False(versions[1].IsCurrent);
            Assert.Equal(smallerNext, versions[1].PayloadJson);
        }
    }

    [Fact]
    public async Task Migration_AddModInstallScenariosPreservesV1PayloadAndSupportsRollback()
    {
        using var database = new TestDatabase();
        var v1Json = BuildV1Catalog();
        var v2Json = BuildV1Catalog(
            databaseVersion: "2.0.0",
            updatedAt: "2026-12-25T11:00:00Z");

        await using (var db = new HubDbContext(database.Options))
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261225130000_AddCatalogFreshnessWatermark");
            var first = new CatalogVersion
            {
                DatabaseVersion = "1.0.0",
                SchemaVersion = 1,
                UpdatedAt = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero),
                FreshnessWatermark = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero),
                ImportedAt = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero),
                ContentHash = ComputeSha256(v1Json),
                PayloadJson = v1Json,
                IsCurrent = false
            };
            db.CatalogVersions.Add(first);
            await db.SaveChangesAsync();
            db.CatalogVersions.Add(new CatalogVersion
            {
                DatabaseVersion = "2.0.0",
                SchemaVersion = 1,
                UpdatedAt = new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.Zero),
                FreshnessWatermark = new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.Zero),
                ImportedAt = new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.Zero),
                ContentHash = ComputeSha256(v2Json),
                PayloadJson = v2Json,
                IsCurrent = true,
                PreviousVersionId = first.Id
            });
            await db.SaveChangesAsync();
        }

        await DatabaseInitializer.InitializeAsync(database.Options);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = database.DatabasePath,
            Pooling = false
        }.ToString();
        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var columnsCommand = connection.CreateCommand();
            columnsCommand.CommandText = """
                SELECT name
                FROM pragma_table_info('ModInstallScenarios')
                ORDER BY cid
                """;
            var columns = new List<string>();
            await using (var reader = await columnsCommand.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    columns.Add(reader.GetString(0));
                }
            }

            Assert.Equal(
                new[] { "ModId", "ModVersion", "ScenarioId", "ScenarioJson" },
                columns);

            await using var fkCommand = connection.CreateCommand();
            fkCommand.CommandText = """
                SELECT COUNT(*)
                FROM pragma_foreign_key_list('ModInstallScenarios')
                WHERE "from" = 'ModId' AND "table" = 'Mods' AND "to" = 'Id' AND on_delete = 'CASCADE'
                """;
            Assert.Equal(1L, (long)(await fkCommand.ExecuteScalarAsync())!);

            await using var indexCommand = connection.CreateCommand();
            indexCommand.CommandText = """
                SELECT COUNT(*)
                FROM pragma_index_list('ModInstallScenarios')
                WHERE name = 'IX_ModInstallScenarios_ScenarioId'
                """;
            Assert.Equal(1L, (long)(await indexCommand.ExecuteScalarAsync())!);

            await using var checkCommand = connection.CreateCommand();
            checkCommand.CommandText = "PRAGMA foreign_key_check;";
            await using var checkReader = await checkCommand.ExecuteReaderAsync();
            Assert.False(await checkReader.ReadAsync());
        }

        await using (var db = new HubDbContext(database.Options))
        {
            var versions = await db.CatalogVersions.AsNoTracking().OrderBy(version => version.Id).ToListAsync();
            Assert.Equal(2, versions.Count);
            Assert.Equal(v1Json, versions[0].PayloadJson);
            Assert.Equal(v2Json, versions[1].PayloadJson);
            Assert.True(versions[1].IsCurrent);
            Assert.Equal(versions[0].Id, versions[1].PreviousVersionId);
        }

        var importer = CreateImporter(database);
        var rollback = await importer.RollbackToPreviousVersionAsync();

        Assert.True(rollback.Succeeded, FormatIssues(rollback.Issues));
        Assert.Equal("1.0.0", rollback.DatabaseVersion);
        var repository = new CompatibilityRepository(database.Options);
        Assert.Single(await repository.GetEntriesBySteamAppIdAsync(100));
        await using (var db = new HubDbContext(database.Options))
        {
            Assert.Equal(0, await db.ModInstallScenarios.CountAsync());
        }
    }

    [Fact]
    public async Task GetInstallTargetAsync_ReturnsCoherentSnapshotForExactVersion()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        var topLevelHash = ComputeSha256("top-level-current");
        var currentVersionHash = ComputeSha256("version-current");
        var historicalVersionHash = ComputeSha256("version-historical");
        var versionsJson = $$"""
            [
              {
                "version": "1.2.0",
                "download_url": "https://example.test/versions/1.2.0.zip",
                "expected_sha256": "{{currentVersionHash}}"
              },
              {
                "version": "1.1.0",
                "download_url": "https://example.test/versions/1.1.0.zip",
                "expected_sha256": "{{historicalVersionHash}}"
              }
            ]
            """;
        var scenariosJson = "[" + ScenarioJson() + ","
            + ScenarioJson(scenarioId: "game-one-mod-1.1.0", modVersion: "1.1.0") + "]";
        var extraModProperties = $$"""
            ,
            "download_url": "https://example.test/top/1.2.0.zip",
            "expected_sha256": "{{topLevelHash}}"
            """;
        var imported = await importer.ImportAsync(BuildV2Catalog(
            trustStatus: "unverified",
            versionsJson: versionsJson,
            scenariosJson: scenariosJson,
            extraModProperties: extraModProperties));
        Assert.True(imported.Succeeded, FormatIssues(imported.Issues));

        var scenarioCatalog = CreateScenarioCatalog(database);
        var current = await scenarioCatalog.GetInstallTargetAsync("game-one-mod", "1.2.0");
        var historical = await scenarioCatalog.GetInstallTargetAsync("game-one-mod", "1.1.0");

        Assert.Equal(InstallScenarioLookupStatus.Found, current.Status);
        Assert.Empty(current.Issues);
        Assert.Equal("game-one-mod", current.ModId);
        Assert.Equal("1.2.0", current.ModVersion);
        Assert.Equal("Game One Mod", current.ModName);
        Assert.Equal(CompatibilityTrustStatus.Unverified, current.TrustStatus);
        Assert.Equal("https://example.test/top/1.2.0.zip", current.DownloadUrl);
        Assert.Equal(topLevelHash, current.ExpectedSha256);
        Assert.NotNull(current.Scenario);
        Assert.Equal("game-one-mod-1.2.0", current.Scenario.ScenarioId);
        Assert.Equal("1.2.0", current.Scenario.ModVersion);

        Assert.Equal(InstallScenarioLookupStatus.Found, historical.Status);
        Assert.Empty(historical.Issues);
        Assert.Equal(CompatibilityTrustStatus.Unverified, historical.TrustStatus);
        Assert.Equal("https://example.test/versions/1.1.0.zip", historical.DownloadUrl);
        Assert.Equal(historicalVersionHash, historical.ExpectedSha256);
        Assert.NotNull(historical.Scenario);
        Assert.Equal("game-one-mod-1.1.0", historical.Scenario.ScenarioId);
        Assert.Equal("1.1.0", historical.Scenario.ModVersion);
    }

    [Fact]
    public async Task GetInstallTargetAsync_FallsBackToMatchingVersionMetadataAndNeverUsesSourceUrl()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        var currentVersionHash = ComputeSha256("version-current");
        var versionsJson = $$"""
            [
              {
                "version": "1.2.0",
                "download_url": "https://example.test/versions/1.2.0.zip",
                "expected_sha256": "{{currentVersionHash}}"
              },
              { "version": "1.1.0" }
            ]
            """;
        Assert.True((await importer.ImportAsync(BuildV2Catalog(versionsJson: versionsJson))).Succeeded);

        var scenarioCatalog = CreateScenarioCatalog(database);
        var target = await scenarioCatalog.GetInstallTargetAsync("game-one-mod", "1.2.0");

        Assert.Equal(InstallScenarioLookupStatus.Found, target.Status);
        Assert.Equal("https://example.test/versions/1.2.0.zip", target.DownloadUrl);
        Assert.NotEqual("https://example.test/mod", target.DownloadUrl);
        Assert.Equal(currentVersionHash, target.ExpectedSha256);
        Assert.NotNull(target.Scenario);
    }

    [Fact]
    public async Task GetInstallTargetAsync_WithoutDownloadMetadata_ReturnsNullInsteadOfSourceUrl()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        Assert.True((await importer.ImportAsync(BuildV2Catalog())).Succeeded);

        var scenarioCatalog = CreateScenarioCatalog(database);
        var target = await scenarioCatalog.GetInstallTargetAsync("game-one-mod", "1.2.0");

        Assert.Equal(InstallScenarioLookupStatus.Found, target.Status);
        Assert.Equal(CompatibilityTrustStatus.Known, target.TrustStatus);
        Assert.Null(target.DownloadUrl);
        Assert.Null(target.ExpectedSha256);
        Assert.NotNull(target.Scenario);
        Assert.Equal("game-one-mod-1.2.0", target.Scenario.ScenarioId);
    }

    [Fact]
    public async Task GetInstallTargetAsync_MissingScenarioForExactVersion_ReturnsNotFoundWithoutDownloadMetadata()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        var extraModProperties = $$"""
            ,
            "download_url": "https://example.test/archive.zip",
            "expected_sha256": "{{ComputeSha256("archive")}}"
            """;
        Assert.True((await importer.ImportAsync(BuildV2Catalog(
            includeScenarios: false,
            extraModProperties: extraModProperties))).Succeeded);

        var scenarioCatalog = CreateScenarioCatalog(database);
        var target = await scenarioCatalog.GetInstallTargetAsync("game-one-mod", "1.2.0");

        Assert.Equal(InstallScenarioLookupStatus.NotFound, target.Status);
        Assert.Null(target.ModId);
        Assert.Null(target.ModVersion);
        Assert.Null(target.ModName);
        Assert.Null(target.TrustStatus);
        Assert.Null(target.DownloadUrl);
        Assert.Null(target.ExpectedSha256);
        Assert.Null(target.Scenario);
        Assert.Empty(target.Issues);
    }

    [Fact]
    public async Task GetInstallTargetAsync_InvalidStoredScenario_ReturnsInvalidWithoutDownloadMetadata()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        var extraModProperties = $$"""
            ,
            "download_url": "https://example.test/archive.zip",
            "expected_sha256": "{{ComputeSha256("archive")}}"
            """;
        Assert.True((await importer.ImportAsync(BuildV2Catalog(
            extraModProperties: extraModProperties))).Succeeded);

        await using (var db = new HubDbContext(database.Options))
        {
            var stored = await db.ModInstallScenarios.SingleAsync();
            stored.ScenarioJson = stored.ScenarioJson.Replace(
                "\"operation\": \"copy_file\"",
                "\"operation\": \"execute\"",
                StringComparison.Ordinal);
            await db.SaveChangesAsync();
        }

        var scenarioCatalog = CreateScenarioCatalog(database);
        var target = await scenarioCatalog.GetInstallTargetAsync("game-one-mod", "1.2.0");

        Assert.Equal(InstallScenarioLookupStatus.Invalid, target.Status);
        Assert.Null(target.Scenario);
        Assert.Null(target.DownloadUrl);
        Assert.Null(target.ExpectedSha256);
        Assert.Contains(target.Issues, issue => issue.Path == "$.actions[0].operation");
    }

    [Fact]
    public async Task ModArchiveDownloadService_UsesDatabaseSnapshotAndNotSourceUrl()
    {
        using var database = new TestDatabase();
        await database.InitializeAsync();
        var importer = CreateImporter(database);
        var archiveBytes = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var expectedSha256 = Convert.ToHexString(SHA256.HashData(archiveBytes)).ToLowerInvariant();
        const string downloadUrl = "https://example.test/releases/game-one-mod-1.2.0.zip";
        var extraModProperties = $$"""
            ,
            "download_url": "{{downloadUrl}}",
            "expected_sha256": "{{expectedSha256}}"
            """;
        Assert.True((await importer.ImportAsync(BuildV2Catalog(
            trustStatus: "unverified",
            extraModProperties: extraModProperties))).Succeeded);

        var scenarioCatalog = CreateScenarioCatalog(database);
        var temporaryRoot = Path.Combine(
            Path.GetDirectoryName(database.DatabasePath)!,
            "downloads");
        var handler = new StubArchiveHttpHandler(archiveBytes);
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            scenarioCatalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporaryRoot });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.True(result.Succeeded);
        Assert.Equal(new Uri(downloadUrl), handler.LastRequestUri);
        Assert.NotEqual(new Uri("https://example.test/mod"), handler.LastRequestUri);
        Assert.Equal(CompatibilityTrustStatus.Unverified, result.TrustStatus);
        Assert.NotNull(result.Scenario);
        Assert.Equal("game-one-mod-1.2.0", result.Scenario.ScenarioId);
        Assert.Equal(expectedSha256, result.ExpectedSha256);
        Assert.Equal(expectedSha256, result.ComputedSha256);
        Assert.True(result.IsSha256Verified);
        Assert.True(File.Exists(result.ArchivePath));
    }

    private static CompatibilityCatalogImporter CreateImporter(TestDatabase database)
    {
        return new CompatibilityCatalogImporter(database.Options, new InstallScenarioValidator());
    }

    private static InstallScenarioCatalog CreateScenarioCatalog(TestDatabase database)
    {
        return new InstallScenarioCatalog(database.Options, new InstallScenarioValidator());
    }

    private static string BuildLargeV1Catalog(int gameCount)
    {
        var source = "Source " + new string('S', 500);
        var games = new StringBuilder();
        for (var index = 0; index < gameCount; index++)
        {
            if (index > 0)
            {
                games.Append(",\n");
            }

            games.Append($$"""
            {
              "steam_app_id": {{1000 + index}},
              "name": "Large Game {{index}}",
              "compatibility": [
                {
                  "type": "native",
                  "support_status": "fully_supported",
                  "trust_status": "known",
                  "features": {},
                  "sources": [
                    {
                      "source": "{{source}}",
                      "url": "https://example.test/source/{{index}}"
                    }
                  ]
                }
              ]
            }
            """);
        }

        return $$"""
        {
          "schema_version": 1,
          "database_version": "1.0.0",
          "updated_at": "2026-12-24T10:00:00Z",
          "games": [{{games}}]
        }
        """;
    }

    private static string BuildV1Catalog(
        string databaseVersion = "1.0.0",
        string updatedAt = "2026-12-24T10:00:00Z",
        string extraModProperties = "")
    {
        return $$"""
        {
          "schema_version": 1,
          "database_version": "{{databaseVersion}}",
          "updated_at": "{{updatedAt}}",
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
                      "id": "game-one-mod",
                      "name": "Game One Mod",
                      "category": "native_mod",
                      "source_url": "https://example.test/mod",
                      "version": "1.2.0",
                      "trust_status": "known",
                      "features": {}{{extraModProperties}}
                    }
                  ]
                }
              ]
            }
          ]
        }
        """;
    }

    private static string BuildV2Catalog(
        string databaseVersion = "2.0.0",
        string updatedAt = "2026-12-25T11:00:00Z",
        string modId = "game-one-mod",
        string modVersion = "1.2.0",
        string trustStatus = "known",
        string versionsJson = """[{"version":"1.2.0"},{"version":"1.1.0"}]""",
        bool includeScenarios = true,
        string? scenariosJson = null,
        string extraModProperties = "")
    {
        var versionsProperty = versionsJson.Length == 0
            ? string.Empty
            : $",\n              \"versions\": {versionsJson}";
        var scenariosProperty = includeScenarios
            ? ",\n              \"install_scenarios\": "
                + (scenariosJson ?? "[" + ScenarioJson() + "]")
            : string.Empty;
        return $$"""
        {
          "schema_version": 2,
          "database_version": "{{databaseVersion}}",
          "updated_at": "{{updatedAt}}",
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
                      "id": "{{modId}}",
                      "name": "Game One Mod",
                      "category": "native_mod",
                      "source_url": "https://example.test/mod",
                      "version": "{{modVersion}}",
                      "trust_status": "{{trustStatus}}",
                      "features": {}{{versionsProperty}}{{scenariosProperty}}{{extraModProperties}}
                    }
                  ]
                }
              ]
            }
          ]
        }
        """;
    }

    private static string ScenarioJson(
        string? scenarioId = null,
        string modId = "game-one-mod",
        string modVersion = "1.2.0",
        string operation = "copy_file",
        string? source = "payload/dinput8.dll",
        string target = "Binaries/Win64/dinput8.dll",
        string backupPolicy = "if_exists",
        int scenarioSchemaVersion = 1,
        string? extraActionProperty = null)
    {
        scenarioId ??= modVersion == "1.1.0" ? "game-one-mod-1.1.0" : "game-one-mod-1.2.0";
        var actionFields = new List<string>
        {
            "\"action_id\": \"copy-dinput8\"",
            $"\"operation\": \"{operation}\""
        };
        if (source is not null)
        {
            actionFields.Add($"\"source\": \"{source}\"");
        }

        actionFields.Add($"\"target\": \"{target}\"");
        actionFields.Add($"\"backup_policy\": \"{backupPolicy}\"");
        if (extraActionProperty is not null)
        {
            actionFields.Add(extraActionProperty);
        }

        return $$"""
        {
          "schema_version": {{scenarioSchemaVersion}},
          "scenario_id": "{{scenarioId}}",
          "mod_id": "{{modId}}",
          "mod_version": "{{modVersion}}",
          "actions": [
            {
              {{string.Join(",\n          ", actionFields)}}
            }
          ]
        }
        """;
    }

    private static string FormatIssues(IEnumerable<CompatibilityValidationIssue> issues)
    {
        return string.Join("; ", issues.Select(issue => $"{issue.Path}: {issue.Message}"));
    }

    private static async Task AssertCatalogStateAsync(
        TestDatabase database,
        string expectedVersion,
        int expectedCatalogVersions,
        int expectedEntries)
    {
        await using var db = new HubDbContext(database.Options);
        Assert.Equal(expectedCatalogVersions, await db.CatalogVersions.CountAsync());
        Assert.Equal(expectedEntries, await db.CompatibilityEntries.CountAsync());
        if (expectedCatalogVersions > 0)
        {
            var current = await db.CatalogVersions.AsNoTracking().SingleAsync(version => version.IsCurrent);
            Assert.Equal(expectedVersion, current.DatabaseVersion);
        }
    }

    private static string ComputeSha256(string content)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static byte[] CreateZipArchive(string entryName, string content)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using var entryStream = entry.Open();
            entryStream.Write(Encoding.UTF8.GetBytes(content));
        }

        return stream.ToArray();
    }

    private sealed class StubArchiveHttpHandler(byte[] content) : HttpMessageHandler
    {
        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastRequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content),
                RequestMessage = request
            });
        }
    }
}

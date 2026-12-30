using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DualSenseHub.Core.Models;
using DualSenseHub.ModInstaller;

namespace DualSenseHub.ModInstaller.Tests;

public sealed class InstallPlanServiceTests
{
    [Fact]
    public async Task BuildPlanAsync_ValidPlan_BuildsExactActionsWarningsAndDoesNotModifyFiles()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(gameDirectory.Path, "Binaries/Win64/dinput8.dll", "old library");
        WriteFile(gameDirectory.Path, "Content/Paks/old.pak", "old pak");
        WriteFile(stagingDirectory.Path, "payload/dinput8.dll", "new library");
        WriteFile(stagingDirectory.Path, "payload/new.dll", "new file");
        var scenario = CreateScenario(
            CopyAction("copy-existing", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"),
            CopyAction("copy-new", "payload/new.dll", "Binaries/Win64/new.dll"),
            DeleteAction("delete-old", "Content/Paks/old.pak"));
        var mod = CreateMod(knownConflicts: "Несовместимо с HUD-модами.");
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario, mod);
        var gameSnapshot = SnapshotDirectory(gameDirectory.Path);
        var stagingSnapshot = SnapshotDirectory(stagingDirectory.Path);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.True(result.Succeeded);
        Assert.Equal(InstallPlanStatus.Ready, result.Status);
        Assert.Empty(result.Issues);
        var plan = Assert.IsType<InstallPlan>(result.Plan);
        Assert.Equal("Test Game", plan.GameName);
        Assert.Equal(42, plan.SteamAppId);
        Assert.Equal("Test Mod", plan.ModName);
        Assert.Equal("test-scenario", plan.ScenarioId);
        Assert.Equal(request.DownloadResult!.ComputedSha256, plan.ArchiveSha256);
        Assert.Equal("1.0.0", plan.ModVersion);
        Assert.Equal(CompatibilityTrustStatus.Known, plan.TrustStatus);
        Assert.Equal(3, plan.Actions.Count);
        Assert.True(plan.RequiresInstallationConfirmation);
        Assert.False(plan.RequiresUnverifiedConfirmation);

        var copyExisting = plan.Actions[0];
        Assert.Equal("copy-existing", copyExisting.ActionId);
        Assert.Equal(InstallScenarioOperation.CopyFile, copyExisting.Operation);
        Assert.Equal("payload/dinput8.dll", copyExisting.SourcePath);
        Assert.Equal("Binaries/Win64/dinput8.dll", copyExisting.TargetPath);
        Assert.Equal("payload/dinput8.dll", copyExisting.StagedRelativePath);
        Assert.Equal(Encoding.UTF8.GetByteCount("new library"), copyExisting.StagedFileSizeBytes);
        Assert.Equal(Sha256Of(Encoding.UTF8.GetBytes("new library")), copyExisting.StagedFileSha256);
        Assert.Equal(InstallPlanTargetState.ExistingFile, copyExisting.TargetState);
        Assert.True(copyExisting.BackupRequired);
        Assert.Equal(
            Path.Combine(gameDirectory.Path, "Binaries", "Win64", "dinput8.dll"),
            copyExisting.ResolvedTargetPath);
        Assert.Contains("payload/dinput8.dll", copyExisting.Description);
        Assert.Contains("Binaries/Win64/dinput8.dll", copyExisting.Description);
        Assert.Contains("резервная копия", copyExisting.Description, StringComparison.OrdinalIgnoreCase);

        var copyNew = plan.Actions[1];
        Assert.Equal("copy-new", copyNew.ActionId);
        Assert.Equal(InstallPlanTargetState.Missing, copyNew.TargetState);
        Assert.False(copyNew.BackupRequired);
        Assert.Equal(Encoding.UTF8.GetByteCount("new file"), copyNew.StagedFileSizeBytes);
        Assert.Equal(Sha256Of(Encoding.UTF8.GetBytes("new file")), copyNew.StagedFileSha256);

        var deleteOld = plan.Actions[2];
        Assert.Equal("delete-old", deleteOld.ActionId);
        Assert.Equal(InstallScenarioOperation.DeleteFile, deleteOld.Operation);
        Assert.Null(deleteOld.SourcePath);
        Assert.Null(deleteOld.StagedRelativePath);
        Assert.Null(deleteOld.StagedFileSha256);
        Assert.Equal("Content/Paks/old.pak", deleteOld.TargetPath);
        Assert.Equal(InstallPlanTargetState.ExistingFile, deleteOld.TargetState);
        Assert.True(deleteOld.BackupRequired);
        Assert.Contains("Удалить", deleteOld.Description);
        Assert.Contains("Content/Paks/old.pak", deleteOld.Description);

        Assert.Contains(plan.Warnings, warning => warning.Code == InstallPlanWarningCode.KnownConflicts);
        Assert.Contains(plan.Warnings, warning => warning.Code == InstallPlanWarningCode.ExistingFilesWillBeModified);
        Assert.DoesNotContain(plan.Warnings, warning => warning.Code == InstallPlanWarningCode.UnverifiedTrustStatus);
        Assert.DoesNotContain(plan.Warnings, warning => warning.Code == InstallPlanWarningCode.GameVersionMismatch);
        Assert.DoesNotContain(plan.Warnings, warning => warning.Code == InstallPlanWarningCode.ArchiveHashNotVerified);

        var userMessage = plan.ToUserMessage();
        Assert.Contains("Test Mod", userMessage);
        Assert.Contains("Test Game", userMessage);
        Assert.Contains("test-scenario", userMessage);
        Assert.Contains(request.DownloadResult!.ComputedSha256!, userMessage);
        Assert.Contains("payload/dinput8.dll", userMessage);
        Assert.Contains("Binaries/Win64/dinput8.dll", userMessage);
        Assert.Contains("Content/Paks/old.pak", userMessage);
        Assert.Contains("Несовместимо с HUD-модами.", userMessage);
        Assert.Contains("обычное подтверждение", userMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Игровые файлы не изменялись", userMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("действий — 3", result.Message);

        Assert.Equal(gameSnapshot, SnapshotDirectory(gameDirectory.Path));
        Assert.Equal(stagingSnapshot, SnapshotDirectory(stagingDirectory.Path));
    }

    [Fact]
    public async Task BuildPlanAsync_UnverifiedMod_AddsWarningAndRequiresAdditionalConfirmation()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"));
        var mod = CreateMod(CompatibilityTrustStatus.Unverified);
        var request = CreateRequest(
            gameDirectory.Path,
            stagingDirectory.Path,
            scenario,
            mod,
            downloadTrust: CompatibilityTrustStatus.Unverified);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.True(result.Succeeded);
        var plan = Assert.IsType<InstallPlan>(result.Plan);
        Assert.True(plan.RequiresUnverifiedConfirmation);
        Assert.Contains(plan.Warnings, warning => warning.Code == InstallPlanWarningCode.UnverifiedTrustStatus);
        Assert.Contains("дополнительное подтверждение", plan.ToUserMessage(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Unverified", result.Message);
        Assert.Contains("Unverified", plan.ToUserMessage());
    }

    [Fact]
    public async Task BuildPlanAsync_PlainLibraryBytes_AreStillReportedAsStagedSize()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        var bytes = new byte[] { 0, 1, 2, 3, 255 };
        WriteFile(stagingDirectory.Path, "payload/file.bin", bytes);
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.bin", "file.bin"));
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.True(result.Succeeded);
        var action = Assert.Single(result.Plan!.Actions);
        Assert.Equal(bytes.Length, action.StagedFileSizeBytes);
    }

    [Fact]
    public async Task BuildPlanAsync_ArchiveHashNotVerified_AddsWarning()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"));
        var request = CreateRequest(
            gameDirectory.Path,
            stagingDirectory.Path,
            scenario,
            isSha256Verified: false);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.True(result.Succeeded);
        Assert.Contains(
            result.Plan!.Warnings,
            warning => warning.Code == InstallPlanWarningCode.ArchiveHashNotVerified);
    }

    public static IEnumerable<object?[]> GameVersionWarningCases()
    {
        yield return ["1.1", "1.0-1.2", Array.Empty<InstallPlanWarningCode>()];
        yield return ["1.1", "1.0, 1.1, 1.2", Array.Empty<InstallPlanWarningCode>()];
        yield return ["1.1.0", "1.0 - 1.2", Array.Empty<InstallPlanWarningCode>()];
        yield return ["1.1-beta", "1.1-beta", Array.Empty<InstallPlanWarningCode>()];
        yield return ["1.3", "1.0-1.2", new[] { InstallPlanWarningCode.GameVersionMismatch }];
        yield return ["1.1", "1.0; 1.2", new[] { InstallPlanWarningCode.GameVersionMismatch }];
        yield return ["build:14523678", "1.31", new[] { InstallPlanWarningCode.GameVersionNotCheckable }];
        yield return ["build:14523678", "build:14523678", Array.Empty<InstallPlanWarningCode>()];
        yield return ["build:14523678", "1.31, build:14523678", Array.Empty<InstallPlanWarningCode>()];
        yield return ["build:14523678", "build:999", new[] { InstallPlanWarningCode.GameVersionMismatch }];
        yield return ["1.31", "build:14523678", new[] { InstallPlanWarningCode.GameVersionNotCheckable }];
        yield return ["1.31", "1.31, build:14523678", Array.Empty<InstallPlanWarningCode>()];
        yield return [null, "1.0-1.2", new[] { InstallPlanWarningCode.GameVersionUnknown }];
        yield return ["1.1", null, new[] { InstallPlanWarningCode.SupportedGameVersionsMissing }];
        yield return [null, null, new[]
        {
            InstallPlanWarningCode.GameVersionUnknown,
            InstallPlanWarningCode.SupportedGameVersionsMissing
        }];
    }

    [Theory]
    [MemberData(nameof(GameVersionWarningCases))]
    public async Task BuildPlanAsync_GameVersionChecks_ProduceExpectedWarnings(
        string? installedVersion,
        string? supportedVersions,
        InstallPlanWarningCode[] expectedCodes)
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"));
        var game = CreateGame(gameDirectory.Path, installedVersion);
        var mod = CreateMod(knownConflicts: null, supportedGameVersions: supportedVersions);
        var request = CreateRequest(
            gameDirectory.Path,
            stagingDirectory.Path,
            scenario,
            mod,
            game: game);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.True(result.Succeeded);
        var versionWarnings = result.Plan!.Warnings
            .Where(warning => warning.Code is InstallPlanWarningCode.GameVersionUnknown
                or InstallPlanWarningCode.SupportedGameVersionsMissing
                or InstallPlanWarningCode.GameVersionMismatch
                or InstallPlanWarningCode.GameVersionNotCheckable)
            .Select(warning => warning.Code)
            .OrderBy(code => code)
            .ToArray();
        Assert.Equal(expectedCodes.OrderBy(code => code).ToArray(), versionWarnings);
    }

    [Fact]
    public async Task BuildPlanAsync_SteamBuildIdWithNormalSupportedVersion_ReportsUnableToCheckInsteadOfMismatch()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"));
        var game = CreateGame(gameDirectory.Path, installedVersion: "build:14523678");
        var mod = CreateMod(supportedGameVersions: "1.31");
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario, mod, game);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.True(result.Succeeded);
        var warning = Assert.Single(
            result.Plan!.Warnings,
            item => item.Code == InstallPlanWarningCode.GameVersionNotCheckable);
        Assert.Contains("проверить не удалось", warning.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("build:14523678", warning.Message);
        Assert.DoesNotContain(
            result.Plan.Warnings,
            item => item.Code == InstallPlanWarningCode.GameVersionMismatch);
        Assert.Contains("проверить не удалось", result.Plan.ToUserMessage(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BuildPlanAsync_SteamBuildIdWithExplicitBuildSupportedVersion_IsCompatible()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"));
        var game = CreateGame(gameDirectory.Path, installedVersion: "build:14523678");
        var mod = CreateMod(supportedGameVersions: "build:14523678");
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario, mod, game);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.True(result.Succeeded);
        Assert.DoesNotContain(
            result.Plan!.Warnings,
            item => item.Code is InstallPlanWarningCode.GameVersionMismatch
                or InstallPlanWarningCode.GameVersionNotCheckable);
    }

    [Fact]
    public async Task BuildPlanAsync_HistoricalVersion_UsesExactVersionSupportedGameVersions()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"), version: "1.0.0");
        var mod = CreateModVersioned(
            currentVersion: "2.0.0",
            exactVersion: "1.0.0",
            supportedGameVersions: "5.0",
            historicalSupportedVersions: "1.0");
        var game = CreateGame(gameDirectory.Path, installedVersion: "1.0");
        var request = CreateRequest(
            gameDirectory.Path,
            stagingDirectory.Path,
            scenario,
            mod,
            game,
            downloadTrust: CompatibilityTrustStatus.Known);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.True(result.Succeeded);
        Assert.DoesNotContain(
            result.Plan!.Warnings,
            warning => warning.Code is InstallPlanWarningCode.GameVersionMismatch
                or InstallPlanWarningCode.SupportedGameVersionsMissing);
    }

    [Fact]
    public async Task BuildPlanAsync_CurrentVersionWithoutTopLevelSupportedVersions_UsesExactVersionMetadata()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"));
        var mod = CreateModVersioned(
            currentVersion: "1.0.0",
            exactVersion: "1.0.0",
            supportedGameVersions: null,
            historicalSupportedVersions: "1.0-1.2");
        var game = CreateGame(gameDirectory.Path, installedVersion: "1.1");
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario, mod, game);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.True(result.Succeeded);
        Assert.DoesNotContain(
            result.Plan!.Warnings,
            warning => warning.Code is InstallPlanWarningCode.GameVersionMismatch
                or InstallPlanWarningCode.SupportedGameVersionsMissing);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("empty-id")]
    [InlineData("empty-name")]
    [InlineData("empty-version")]
    [InlineData("invalid-app-id")]
    public async Task BuildPlanAsync_InvalidModMetadata_ReturnsInvalidMod(string? caseName)
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"));
        var mod = caseName switch
        {
            null => null,
            "empty-id" => WithMod(CreateMod(), value => value.Id = " "),
            "empty-name" => WithMod(CreateMod(), value => value.Name = " "),
            "empty-version" => WithMod(CreateMod(), value => value.Version = " "),
            "invalid-app-id" => CreateMod(steamAppId: 0),
            _ => throw new InvalidOperationException()
        };
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario, game: CreateGame(gameDirectory.Path))
            with { Mod = mod };

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.Equal(InstallPlanStatus.InvalidMod, result.Status);
        Assert.Null(result.Plan);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-installed")]
    [InlineData("missing-directory")]
    [InlineData("relative-path")]
    [InlineData("invalid-app-id")]
    public async Task BuildPlanAsync_InvalidGame_ReturnsInvalidGame(string? caseName)
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"));
        var game = caseName switch
        {
            null => null,
            "not-installed" => CreateGame(gameDirectory.Path, isInstalled: false),
            "missing-directory" => CreateGame(Path.Combine(gameDirectory.Path, "missing")),
            "relative-path" => CreateGame("relative\\game"),
            "invalid-app-id" => CreateGame(gameDirectory.Path, steamAppId: 0),
            _ => throw new InvalidOperationException()
        };
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario, game: game) with { Game = game };

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.Equal(InstallPlanStatus.InvalidGame, result.Status);
        Assert.False(result.Succeeded);
        Assert.Null(result.Plan);
        Assert.NotEmpty(result.Message);
    }

    [Fact]
    public async Task BuildPlanAsync_GameDirectoryIsJunction_ReturnsInvalidGame()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var stagingDirectory = new TemporaryDirectory();
        using var baseDirectory = new TemporaryDirectory();
        var targetDirectory = Path.Combine(baseDirectory.Path, "game");
        Directory.CreateDirectory(targetDirectory);
        var junctionPath = Path.Combine(baseDirectory.Path, "game-junction");
        if (!TryCreateJunction(junctionPath, targetDirectory))
        {
            return;
        }

        try
        {
            WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
            var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"));
            var request = CreateRequest(
                junctionPath,
                stagingDirectory.Path,
                scenario,
                game: CreateGame(junctionPath));

            var result = await new InstallPlanService().BuildPlanAsync(request);

            Assert.Equal(InstallPlanStatus.InvalidGame, result.Status);
            Assert.Null(result.Plan);
            Assert.Contains("точк", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.EnumerateFileSystemEntries(targetDirectory));
        }
        finally
        {
            TryDeleteJunction(junctionPath);
        }
    }

    [Fact]
    public async Task BuildPlanAsync_ModForDifferentGame_ReturnsModGameMismatch()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"));
        var mod = CreateMod(steamAppId: 999);
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario, mod);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.Equal(InstallPlanStatus.ModGameMismatch, result.Status);
        Assert.Null(result.Plan);
    }

    [Theory]
    [InlineData("wrong-mod-id")]
    [InlineData("wrong-version")]
    public async Task BuildPlanAsync_ScenarioBindingMismatch_ReturnsModVersionMismatch(string mismatch)
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(
            CopyAction("copy-file", "payload/file.dll", "file.dll"),
            modId: mismatch == "wrong-mod-id" ? "other-mod" : "test-mod",
            version: mismatch == "wrong-version" ? "9.9.9" : "1.0.0");
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.Equal(InstallPlanStatus.ModVersionMismatch, result.Status);
        Assert.Null(result.Plan);
    }

    [Fact]
    public async Task BuildPlanAsync_TrustStatusMismatchBetweenModAndDownload_ReturnsInvalidMod()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"));
        var request = CreateRequest(
            gameDirectory.Path,
            stagingDirectory.Path,
            scenario,
            CreateMod(CompatibilityTrustStatus.Known),
            downloadTrust: CompatibilityTrustStatus.Unverified);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.Equal(InstallPlanStatus.InvalidMod, result.Status);
        Assert.Null(result.Plan);
    }

    [Fact]
    public async Task BuildPlanAsync_FailedOrIncompleteDownload_ReturnsInvalidDownload()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"));
        var valid = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);

        var failedDownload = valid with
        {
            DownloadResult = valid.DownloadResult! with { Status = ModArchiveDownloadStatus.NetworkError }
        };
        var missingTrust = valid with
        {
            DownloadResult = valid.DownloadResult! with { TrustStatus = null }
        };
        var missingArchiveHash = valid with
        {
            DownloadResult = valid.DownloadResult! with { ComputedSha256 = null }
        };
        var invalidArchiveHash = valid with
        {
            DownloadResult = valid.DownloadResult! with { ComputedSha256 = "not-a-sha256" }
        };
        var mismatchedExpectedHash = valid with
        {
            DownloadResult = valid.DownloadResult! with { ExpectedSha256 = new string('b', 64) }
        };

        var service = new InstallPlanService();
        Assert.Equal(InstallPlanStatus.InvalidDownload, (await service.BuildPlanAsync(failedDownload)).Status);
        Assert.Equal(InstallPlanStatus.InvalidDownload, (await service.BuildPlanAsync(missingTrust)).Status);
        Assert.Equal(InstallPlanStatus.InvalidDownload, (await service.BuildPlanAsync(missingArchiveHash)).Status);
        Assert.Equal(InstallPlanStatus.InvalidDownload, (await service.BuildPlanAsync(invalidArchiveHash)).Status);
        Assert.Equal(InstallPlanStatus.InvalidDownload, (await service.BuildPlanAsync(mismatchedExpectedHash)).Status);
        Assert.Equal(InstallPlanStatus.InvalidDownload, (await service.BuildPlanAsync(valid with { DownloadResult = null })).Status);
    }

    [Fact]
    public async Task BuildPlanAsync_InvalidScenarioModel_ReturnsInvalidScenarioWithIssues()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        var scenario = CreateScenario(
            new InstallScenarioAction(
                "copy-file",
                InstallScenarioOperation.DeleteFile,
                SourcePath: "payload/should-not-exist.dll",
                TargetPath: "file.dll",
                BackupPolicy: InstallScenarioBackupPolicy.Required));
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.Equal(InstallPlanStatus.InvalidScenario, result.Status);
        Assert.Null(result.Plan);
        Assert.Contains(result.Issues, issue => issue.Path == "$.actions[0].source");
    }

    [Fact]
    public async Task BuildPlanAsync_InvalidStagingMapping_ReturnsInvalidStaging()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"));
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);
        var staging = request.StagingResult!;
        var validFile = Assert.Single(staging.Files);

        var failedStaging = request with
        {
            StagingResult = staging with { Status = ModArchiveStagingStatus.StorageError }
        };
        var nullStaging = request with { StagingResult = null };
        var nullFiles = request with
        {
            StagingResult = staging with { Files = null! }
        };
        var missingStagingDirectory = request with
        {
            StagingResult = staging with { StagingDirectoryPath = Path.Combine(stagingDirectory.Path, "missing") }
        };
        var missingArchiveHash = request with
        {
            StagingResult = staging with { ArchiveSha256 = null }
        };
        var invalidArchiveHash = request with
        {
            StagingResult = staging with { ArchiveSha256 = "not-a-sha256" }
        };
        var wrongArchiveHash = request with
        {
            StagingResult = staging with { ArchiveSha256 = new string('c', 64) }
        };
        var missingScenarioId = request with
        {
            StagingResult = staging with { ScenarioId = null }
        };
        var wrongScenarioId = request with
        {
            StagingResult = staging with { ScenarioId = "other-scenario" }
        };
        var missingMapping = request with
        {
            StagingResult = staging with { Files = [] }
        };
        var wrongTarget = request with
        {
            StagingResult = staging with
            {
                Files = [validFile with { TargetPath = "other.dll" }]
            }
        };
        var wrongSource = request with
        {
            StagingResult = staging with
            {
                Files = [validFile with { SourcePath = "payload/other.dll" }]
            }
        };
        var duplicateAction = request with
        {
            StagingResult = staging with
            {
                Files =
                [
                    .. staging.Files,
                    validFile with { ActionId = "COPY-FILE" }
                ]
            }
        };
        var extraMapping = request with
        {
            StagingResult = staging with
            {
                Files =
                [
                    .. staging.Files,
                    validFile with { ActionId = "unknown-action" }
                ]
            }
        };
        var missingStagedFile = request with
        {
            StagingResult = staging with
            {
                Files = [validFile with { StagedRelativePath = "payload/missing.dll" }]
            }
        };
        var stagedFileIsDirectory = request with
        {
            StagingResult = staging with
            {
                Files = [validFile with { StagedRelativePath = "payload" }]
            }
        };
        var escapingStagedFile = request with
        {
            StagingResult = staging with
            {
                Files = [validFile with { StagedRelativePath = "../outside.dll" }]
            }
        };
        var missingFileHash = request with
        {
            StagingResult = staging with
            {
                Files = [validFile with { Sha256 = null }]
            }
        };
        var invalidFileHash = request with
        {
            StagingResult = staging with
            {
                Files = [validFile with { Sha256 = "xyz" }]
            }
        };
        var negativeFileSize = request with
        {
            StagingResult = staging with
            {
                Files = [validFile with { SizeBytes = -1 }]
            }
        };
        var stagedSizeMismatch = request with
        {
            StagingResult = staging with
            {
                Files = [validFile with { SizeBytes = validFile.SizeBytes + 1 }]
            }
        };
        var stagingRootIsFile = request with
        {
            StagingResult = staging with { StagingDirectoryPath = Path.Combine(stagingDirectory.Path, "payload", "file.dll") }
        };

        var service = new InstallPlanService();
        foreach (var invalid in new[]
                 {
                     failedStaging,
                     nullStaging,
                     nullFiles,
                     missingStagingDirectory,
                     missingArchiveHash,
                     invalidArchiveHash,
                     wrongArchiveHash,
                     missingScenarioId,
                     wrongScenarioId,
                     missingMapping,
                     wrongTarget,
                     wrongSource,
                     duplicateAction,
                     extraMapping,
                     missingStagedFile,
                     stagedFileIsDirectory,
                     escapingStagedFile,
                     missingFileHash,
                     invalidFileHash,
                     negativeFileSize,
                     stagedSizeMismatch,
                     stagingRootIsFile
                 })
        {
            var result = await service.BuildPlanAsync(invalid);
            Assert.Equal(InstallPlanStatus.InvalidStaging, result.Status);
            Assert.Null(result.Plan);
        }
    }

    [Fact]
    public async Task BuildPlanAsync_CopyTargetIsDirectory_ReturnsTargetConflict()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        Directory.CreateDirectory(Path.Combine(gameDirectory.Path, "occupied.dll"));
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "occupied.dll"));
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.Equal(InstallPlanStatus.TargetConflict, result.Status);
        Assert.Null(result.Plan);
        Assert.Contains(result.Issues, issue => issue.Path == "$.actions[0].target");
        Assert.Contains("папкой", result.Issues[0].Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(Path.Combine(gameDirectory.Path, "occupied.dll")));
    }

    [Fact]
    public async Task BuildPlanAsync_CopyParentPathIsFile_ReturnsTargetConflict()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(gameDirectory.Path, "Binaries", "file blocking directory");
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "Binaries/Win64/file.dll"));
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.Equal(InstallPlanStatus.TargetConflict, result.Status);
        Assert.Null(result.Plan);
        Assert.Contains("занят файлом", result.Issues[0].Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("directory")]
    public async Task BuildPlanAsync_DeleteTargetUnavailable_ReturnsTargetConflict(string state)
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        if (state == "directory")
        {
            Directory.CreateDirectory(Path.Combine(gameDirectory.Path, "old.pak"));
        }

        var scenario = CreateScenario(DeleteAction("delete-old", "old.pak"));
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.Equal(InstallPlanStatus.TargetConflict, result.Status);
        Assert.Null(result.Plan);
        Assert.Contains(result.Issues, issue => issue.Path == "$.actions[0].target");
        if (state == "directory")
        {
            Assert.True(Directory.Exists(Path.Combine(gameDirectory.Path, "old.pak")));
        }
        else
        {
            Assert.False(File.Exists(Path.Combine(gameDirectory.Path, "old.pak")));
        }
    }

    [Fact]
    public async Task BuildPlanAsync_ExistingEntryWithDifferentCase_IsReportedAsExistingTarget()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(gameDirectory.Path, "Binaries/Win64/DInput8.dll", "old");
        WriteFile(stagingDirectory.Path, "payload/dinput8.dll", "new");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/dinput8.dll", "binaries/win64/dinput8.dll"));
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.True(result.Succeeded);
        var action = Assert.Single(result.Plan!.Actions);
        Assert.Equal(InstallPlanTargetState.ExistingFile, action.TargetState);
        Assert.True(action.BackupRequired);
        Assert.Equal("DInput8.dll", Path.GetFileName(action.ResolvedTargetPath));
    }

    [Fact]
    public async Task BuildPlanAsync_TargetBelowJunction_ReturnsTargetConflictWithoutWriting()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        using var outsideDirectory = new TemporaryDirectory();
        var junctionPath = Path.Combine(gameDirectory.Path, "linked");
        if (!TryCreateJunction(junctionPath, outsideDirectory.Path))
        {
            return;
        }

        try
        {
            WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
            var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "linked/file.dll"));
            var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);

            var result = await new InstallPlanService().BuildPlanAsync(request);

            Assert.Equal(InstallPlanStatus.TargetConflict, result.Status);
            Assert.Null(result.Plan);
            Assert.Contains("точк", result.Issues[0].Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.EnumerateFileSystemEntries(outsideDirectory.Path));
        }
        finally
        {
            TryDeleteJunction(junctionPath);
        }
    }

    [Fact]
    public async Task BuildPlanAsync_TargetIsJunction_ReturnsTargetConflictWithoutWriting()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        using var outsideDirectory = new TemporaryDirectory();
        var junctionPath = Path.Combine(gameDirectory.Path, "linked.dll");
        if (!TryCreateJunction(junctionPath, outsideDirectory.Path))
        {
            return;
        }

        try
        {
            WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
            var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "linked.dll"));
            var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);

            var result = await new InstallPlanService().BuildPlanAsync(request);

            Assert.Equal(InstallPlanStatus.TargetConflict, result.Status);
            Assert.Null(result.Plan);
            Assert.Contains("точк", result.Issues[0].Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.EnumerateFileSystemEntries(outsideDirectory.Path));
        }
        finally
        {
            TryDeleteJunction(junctionPath);
        }
    }

    [Fact]
    public async Task BuildPlanAsync_StagingScenarioIdMismatch_ReturnsInvalidStaging()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll"));
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);
        request = request with
        {
            StagingResult = request.StagingResult! with { ScenarioId = "other-scenario" }
        };

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.Equal(InstallPlanStatus.InvalidStaging, result.Status);
        Assert.Null(result.Plan);
        Assert.Contains(result.Issues, issue => issue.Path == "$.staging.scenarioId");
    }

    [Fact]
    public async Task BuildPlanAsync_ShortNameTargetResolvingToExistingFile_ReturnsTargetConflict()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        const string longFileName = "LongFileName.dll";
        WriteFile(gameDirectory.Path, longFileName, "old");
        var shortFileName = TryGetShortComponent(Path.Combine(gameDirectory.Path, longFileName));
        if (shortFileName is null
            || string.Equals(shortFileName, longFileName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        WriteFile(stagingDirectory.Path, "payload/file.dll", "new");
        var scenario = CreateScenario(CopyAction("copy-file", "payload/file.dll", shortFileName));
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);
        var before = SnapshotDirectory(gameDirectory.Path);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.Equal(InstallPlanStatus.TargetConflict, result.Status);
        Assert.Null(result.Plan);
        Assert.Contains(result.Issues, issue => issue.Path == "$.actions[0].target");
        Assert.Contains("коротк", result.Issues[0].Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, SnapshotDirectory(gameDirectory.Path));
    }

    [Fact]
    public async Task BuildPlanAsync_ShortNameParentResolvingToExistingDirectory_ReturnsTargetConflict()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        const string longDirectoryName = "LongDirectoryName";
        WriteFile(gameDirectory.Path, $"{longDirectoryName}/dinput8.dll", "old");
        var shortDirectoryName = TryGetShortComponent(Path.Combine(gameDirectory.Path, longDirectoryName));
        if (shortDirectoryName is null
            || string.Equals(shortDirectoryName, longDirectoryName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        WriteFile(stagingDirectory.Path, "payload/file.dll", "new");
        var scenario = CreateScenario(
            CopyAction("copy-file", "payload/file.dll", $"{shortDirectoryName}/dinput8.dll"));
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);
        var before = SnapshotDirectory(gameDirectory.Path);

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.Equal(InstallPlanStatus.TargetConflict, result.Status);
        Assert.Null(result.Plan);
        Assert.Contains(result.Issues, issue => issue.Path == "$.actions[0].target");
        Assert.Contains("коротк", result.Issues[0].Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, SnapshotDirectory(gameDirectory.Path));
    }

    [Fact]
    public async Task BuildPlanAsync_RepeatedSourceActions_ShareStagedFileMapping()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/shared.dll", "shared payload");
        var scenario = CreateScenario(
            CopyAction("copy-one", "payload/shared.dll", "one.dll"),
            CopyAction("copy-two", "Payload/Shared.dll", "two.dll"));
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);
        var sharedBytes = Encoding.UTF8.GetBytes("shared payload");
        var sharedHash = Sha256Of(sharedBytes);
        // Real staging keeps each action's exact SourcePath/TargetPath and shares the canonical
        // staged relative path for both actions that reference the same archive entry.
        request = request with
        {
            StagingResult = request.StagingResult! with
            {
                Files =
                [
                    new StagedArchiveFile(
                        "copy-one", "payload/shared.dll", "one.dll", "payload/shared.dll",
                        sharedBytes.Length, sharedHash),
                    new StagedArchiveFile(
                        "copy-two", "Payload/Shared.dll", "two.dll", "payload/shared.dll",
                        sharedBytes.Length, sharedHash)
                ]
            }
        };

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Plan!.Actions.Count);
        Assert.All(result.Plan.Actions, action => Assert.Equal("payload/shared.dll", action.StagedRelativePath));
        Assert.All(
            result.Plan.Actions,
            action => Assert.Equal(Encoding.UTF8.GetByteCount("shared payload"), action.StagedFileSizeBytes));
        Assert.All(
            result.Plan.Actions,
            action => Assert.Equal(sharedHash, action.StagedFileSha256));
    }

    [Fact]
    public async Task BuildPlanAsync_RepeatedSourceWithConflictingStagedMetadata_ReturnsInvalidStaging()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        var sharedBytes = Encoding.UTF8.GetBytes("shared payload");
        var sharedHash = Sha256Of(sharedBytes);
        WriteFile(stagingDirectory.Path, "payload/shared.dll", sharedBytes);
        var scenario = CreateScenario(
            CopyAction("copy-one", "payload/shared.dll", "one.dll"),
            CopyAction("copy-two", "payload/shared.dll", "two.dll"));
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);
        request = request with
        {
            StagingResult = request.StagingResult! with
            {
                Files =
                [
                    new StagedArchiveFile(
                        "copy-one", "payload/shared.dll", "one.dll", "payload/shared.dll",
                        sharedBytes.Length, sharedHash),
                    new StagedArchiveFile(
                        "copy-two", "payload/shared.dll", "two.dll", "payload/shared.dll",
                        sharedBytes.Length, new string('d', 64))
                ]
            }
        };

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.Equal(InstallPlanStatus.InvalidStaging, result.Status);
        Assert.Null(result.Plan);
        Assert.Contains(result.Issues, issue => issue.Path == "$.actions[1].source");
    }

    [Fact]
    public async Task BuildPlanAsync_StagingFromDifferentVersionDownload_ReturnsInvalidStaging()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        using var gameDirectory = new TemporaryDirectory();
        WriteFile(gameDirectory.Path, "file.dll", "existing");
        var scenario11 = CreateScenario(
            CopyAction("copy-file", "payload/file.dll", "file.dll"),
            version: "1.1.0");
        var scenario10 = CreateScenario(
            CopyAction("copy-file", "payload/file.dll", "file.dll"),
            version: "1.0.0");
        var archive11Bytes = CreateZipArchive(("payload/file.dll", Encoding.UTF8.GetBytes("version 1.1 payload")));
        var archive10Bytes = CreateZipArchive(("payload/file.dll", Encoding.UTF8.GetBytes("version 1.0 payload")));
        var archive11Path = Path.Combine(archiveDirectory.Path, "archive-1.1.zip");
        var archive10Path = Path.Combine(archiveDirectory.Path, "archive-1.0.zip");
        await File.WriteAllBytesAsync(archive11Path, archive11Bytes);
        await File.WriteAllBytesAsync(archive10Path, archive10Bytes);
        var hash11 = Sha256Of(archive11Bytes);
        var hash10 = Sha256Of(archive10Bytes);
        var download11 = CreateDownload(
            scenario11,
            CompatibilityTrustStatus.Known,
            isSha256Verified: true,
            archivePath: archive11Path,
            expectedSha256: hash11,
            computedSha256: hash11);
        var download10 = CreateDownload(
            scenario10,
            CompatibilityTrustStatus.Known,
            isSha256Verified: true,
            archivePath: archive10Path,
            expectedSha256: hash10,
            computedSha256: hash10);
        var mod = CreateMod();
        mod.Version = "1.1.0";
        var stagingService = new ModArchiveStagingService(
            new ModArchiveStagingOptions { TemporaryRoot = stagingRoot.Path });
        var staging10 = await stagingService.StageAsync(download10);
        Assert.True(staging10.Succeeded);

        var result = await new InstallPlanService().BuildPlanAsync(new InstallPlanRequest(
            CreateGame(gameDirectory.Path),
            mod,
            download11,
            staging10));

        Assert.Equal(InstallPlanStatus.InvalidStaging, result.Status);
        Assert.Null(result.Plan);
        Assert.Contains("другому архиву", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(result.Issues, issue => issue.Path == "$.staging.archiveSha256");
    }

    [Fact]
    public async Task BuildPlanAsync_DeleteOnlyScenario_DoesNotRequireStagedFiles()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(gameDirectory.Path, "old.pak", "old");
        var scenario = CreateScenario(DeleteAction("delete-old", "old.pak"));
        var request = CreateRequest(gameDirectory.Path, stagingDirectory.Path, scenario);
        request = request with
        {
            StagingResult = new ModArchiveStagingResult(
                ModArchiveStagingStatus.Succeeded,
                stagingDirectory.Path,
                [],
                "empty staging",
                [],
                request.DownloadResult!.ComputedSha256,
                scenario.ScenarioId)
        };

        var result = await new InstallPlanService().BuildPlanAsync(request);

        Assert.True(result.Succeeded);
        var action = Assert.Single(result.Plan!.Actions);
        Assert.Equal(InstallScenarioOperation.DeleteFile, action.Operation);
        Assert.Null(action.StagedRelativePath);
        Assert.Equal(InstallPlanTargetState.ExistingFile, action.TargetState);
        Assert.True(action.BackupRequired);
    }

    [Fact]
    public async Task BuildPlanAsync_IntegrationWithStaging_ProducesReadyPlanAndLeavesGameUntouched()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        using var gameDirectory = new TemporaryDirectory();
        WriteFile(gameDirectory.Path, "Binaries/Win64/dinput8.dll", "old");
        WriteFile(gameDirectory.Path, "old.pak", "old pak");
        var archiveBytes = CreateZipArchive(
            ("payload/dinput8.dll", Encoding.UTF8.GetBytes("new library")),
            ("payload/new.dll", Encoding.UTF8.GetBytes("new file")));
        var archivePath = Path.Combine(archiveDirectory.Path, "archive.zip");
        await File.WriteAllBytesAsync(archivePath, archiveBytes);
        var sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(archiveBytes)).ToLowerInvariant();
        var scenario = CreateScenario(
            CopyAction("copy-existing", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"),
            CopyAction("copy-new", "payload/new.dll", "Binaries/Win64/new.dll"),
            DeleteAction("delete-old", "old.pak"));
        var mod = CreateMod();
        var download = CreateDownload(
            scenario,
            CompatibilityTrustStatus.Known,
            isSha256Verified: true,
            archivePath: archivePath,
            expectedSha256: sha256,
            computedSha256: sha256);
        var stagingService = new ModArchiveStagingService(
            new ModArchiveStagingOptions { TemporaryRoot = stagingRoot.Path });
        var staging = await stagingService.StageAsync(download);
        Assert.True(staging.Succeeded);
        var gameSnapshot = SnapshotDirectory(gameDirectory.Path);

        var result = await new InstallPlanService().BuildPlanAsync(new InstallPlanRequest(
            CreateGame(gameDirectory.Path),
            mod,
            download,
            staging));

        Assert.True(result.Succeeded);
        Assert.Equal(3, result.Plan!.Actions.Count);
        Assert.Equal(
            [InstallPlanTargetState.ExistingFile, InstallPlanTargetState.Missing, InstallPlanTargetState.ExistingFile],
            result.Plan.Actions.Select(action => action.TargetState).ToArray());
        Assert.Equal(gameSnapshot, SnapshotDirectory(gameDirectory.Path));
        Assert.False(Directory.Exists(Path.Combine(gameDirectory.Path, "backup")));
    }

    [Fact]
    public async Task BuildPlanAsync_PreCanceled_ThrowsOperationCanceledException()
    {
        using var gameDirectory = new TemporaryDirectory();
        using var stagingDirectory = new TemporaryDirectory();
        WriteFile(stagingDirectory.Path, "payload/file.dll", "payload");
        var request = CreateRequest(
            gameDirectory.Path,
            stagingDirectory.Path,
            CreateScenario(CopyAction("copy-file", "payload/file.dll", "file.dll")));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => new InstallPlanService().BuildPlanAsync(request, cancellation.Token).GetAwaiter().GetResult());
        await Task.CompletedTask;
    }

    private static InstallPlanRequest CreateRequest(
        string gamePath,
        string stagingPath,
        InstallScenario scenario,
        Mod? mod = null,
        Game? game = null,
        CompatibilityTrustStatus downloadTrust = CompatibilityTrustStatus.Known,
        bool isSha256Verified = true)
    {
        mod ??= CreateMod(downloadTrust);
        game ??= CreateGame(gamePath);
        var download = CreateDownload(scenario, downloadTrust, isSha256Verified);
        var staging = CreateStagingResult(stagingPath, scenario, download.ComputedSha256!);
        return new InstallPlanRequest(game, mod, download, staging);
    }

    private static Game CreateGame(
        string installPath,
        string? installedVersion = "1.1",
        int steamAppId = 42,
        bool isInstalled = true)
    {
        return new Game
        {
            Id = 1,
            SteamAppId = steamAppId,
            Name = "Test Game",
            InstallPath = installPath,
            InstalledVersion = installedVersion,
            DiscoverySource = "Steam",
            LastScannedAt = DateTimeOffset.UtcNow,
            IsInstalled = isInstalled
        };
    }

    private static Mod CreateMod(
        CompatibilityTrustStatus trustStatus = CompatibilityTrustStatus.Known,
        string? knownConflicts = null,
        string? supportedGameVersions = "1.0-1.2",
        int steamAppId = 42)
    {
        return new Mod
        {
            Id = "test-mod",
            SteamAppId = steamAppId,
            Name = "Test Mod",
            Category = CompatibilityCategory.NativeMod,
            SourceUrl = "https://example.test/mod",
            Version = "1.0.0",
            SupportedGameVersions = supportedGameVersions,
            TrustStatus = trustStatus,
            KnownConflicts = knownConflicts
        };
    }

    private static Mod WithMod(Mod mod, Action<Mod> configure)
    {
        configure(mod);
        return mod;
    }

    private static Mod CreateModVersioned(
        string currentVersion,
        string exactVersion,
        string? supportedGameVersions,
        string? historicalSupportedVersions)
    {
        return new Mod
        {
            Id = "test-mod",
            SteamAppId = 42,
            Name = "Test Mod",
            Category = CompatibilityCategory.NativeMod,
            SourceUrl = "https://example.test/mod",
            Version = currentVersion,
            SupportedGameVersions = supportedGameVersions,
            TrustStatus = CompatibilityTrustStatus.Known,
            Versions =
            [
                new ModVersion
                {
                    ModId = "test-mod",
                    Version = exactVersion,
                    SupportedGameVersions = historicalSupportedVersions
                }
            ]
        };
    }

    private static InstallScenario CreateScenario(
        InstallScenarioAction action,
        string modId = "test-mod",
        string version = "1.0.0")
    {
        return CreateScenario([action], modId, version);
    }

    private static InstallScenario CreateScenario(
        params InstallScenarioAction[] actions)
    {
        return CreateScenario(actions, "test-mod", "1.0.0");
    }

    private static InstallScenario CreateScenario(
        InstallScenarioAction[] actions,
        string modId,
        string version)
    {
        return new InstallScenario(
            InstallScenarioContract.SupportedSchemaVersion,
            "test-scenario",
            modId,
            version,
            actions);
    }

    private static InstallScenarioAction CopyAction(string actionId, string source, string target)
    {
        return new InstallScenarioAction(
            actionId,
            InstallScenarioOperation.CopyFile,
            source,
            target,
            InstallScenarioBackupPolicy.IfExists);
    }

    private static InstallScenarioAction DeleteAction(string actionId, string target)
    {
        return new InstallScenarioAction(
            actionId,
            InstallScenarioOperation.DeleteFile,
            null,
            target,
            InstallScenarioBackupPolicy.Required);
    }

    private static ModArchiveDownloadResult CreateDownload(
        InstallScenario scenario,
        CompatibilityTrustStatus trustStatus,
        bool isSha256Verified,
        string? archivePath = null,
        string? expectedSha256 = null,
        string? computedSha256 = null)
    {
        return new ModArchiveDownloadResult(
            ModArchiveDownloadStatus.Succeeded,
            archivePath ?? Path.Combine(Path.GetTempPath(), "unused-archive.zip"),
            Path.GetDirectoryName(archivePath ?? Path.Combine(Path.GetTempPath(), "unused-archive.zip")),
            0,
            computedSha256 ?? new string('a', 64),
            expectedSha256,
            isSha256Verified,
            trustStatus,
            scenario,
            "downloaded",
            []);
    }

    private static ModArchiveStagingResult CreateStagingResult(
        string stagingPath,
        InstallScenario scenario,
        string archiveSha256)
    {
        var files = new List<StagedArchiveFile>();
        foreach (var action in scenario.Actions)
        {
            if (action.Operation != InstallScenarioOperation.CopyFile)
            {
                continue;
            }

            var source = action.SourcePath!;
            var relativePath = source;
            var fullPath = Path.Combine(stagingPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
            {
                WriteFile(stagingPath, relativePath, $"staged:{relativePath}");
            }

            var bytes = File.ReadAllBytes(fullPath);
            files.Add(new StagedArchiveFile(
                action.ActionId,
                source,
                action.TargetPath,
                relativePath,
                bytes.LongLength,
                Sha256Of(bytes)));
        }

        return new ModArchiveStagingResult(
            ModArchiveStagingStatus.Succeeded,
            stagingPath,
            files,
            "staged",
            [],
            archiveSha256,
            scenario.ScenarioId);
    }

    private static string Sha256Of(byte[] bytes)
    {
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static string? TryGetShortComponent(string longPath)
    {
        try
        {
            var buffer = new StringBuilder(1024);
            var length = GetShortPathName(longPath, buffer, (uint)buffer.Capacity);
            if (length == 0 || length >= buffer.Capacity)
            {
                return null;
            }

            return Path.GetFileName(buffer.ToString());
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathName(string lpszLongPath, StringBuilder lpszShortPath, uint cchBuffer);

    private static void WriteFile(string root, string relativePath, string content)
    {
        WriteFile(root, relativePath, Encoding.UTF8.GetBytes(content));
    }

    private static void WriteFile(string root, string relativePath, byte[] content)
    {
        var fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(fullPath, content);
    }

    private static byte[] CreateZipArchive(params (string Name, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal);
                using var entryStream = entry.Open();
                entryStream.Write(content);
            }
        }

        return stream.ToArray();
    }

    private static string SnapshotDirectory(string root)
    {
        var builder = new StringBuilder();
        foreach (var entry in Directory
                     .EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            var relative = Path.GetRelativePath(root, entry);
            builder.Append(relative);
            if (File.Exists(entry))
            {
                builder.Append('=');
                builder.Append(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(entry))));
            }

            builder.Append('\n');
        }

        return builder.ToString();
    }

    private static bool TryCreateJunction(string junctionPath, string targetPath)
    {
        using var process = Process.Start(new ProcessStartInfo(
            "cmd.exe",
            $"/c mklink /J \"{junctionPath}\" \"{targetPath}\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        });
        if (process is null)
        {
            return false;
        }

        process.WaitForExit();
        return process.ExitCode == 0;
    }

    private static void TryDeleteJunction(string junctionPath)
    {
        try
        {
            Directory.Delete(junctionPath);
        }
        catch (IOException)
        {
            // Best-effort removal of the test junction.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort removal of the test junction.
        }
    }
}

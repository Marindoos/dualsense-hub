using DualSenseHub.Core.Models;
using DualSenseHub.ModInstaller;

namespace DualSenseHub.ModInstaller.Tests;

public sealed class InstallConfirmationServiceTests
{
    [Fact]
    public void Confirm_KnownPlanWithOrdinaryConfirmation_ReturnsConfirmedWithoutTouchingFiles()
    {
        using var gameDirectory = new TemporaryDirectory();
        WriteFile(gameDirectory.Path, "Binaries/Win64/dinput8.dll", "original library");
        var before = SnapshotDirectory(gameDirectory.Path);
        var planResult = CreateReadyPlan(
            gameDirectory.Path,
            CompatibilityTrustStatus.Known,
            "Binaries/Win64/dinput8.dll");
        var service = new InstallConfirmationService();

        var result = service.Confirm(
            planResult,
            new InstallConfirmationDecision(
                ConfirmInstallation: true,
                ConfirmUnverifiedCompatibility: false));

        Assert.Equal(InstallConfirmationStatus.Confirmed, result.Status);
        Assert.True(result.IsConfirmed);
        Assert.Same(planResult.Plan, result.Plan);
        Assert.Contains("подтверждена", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, SnapshotDirectory(gameDirectory.Path));
        Assert.False(Directory.Exists(Path.Combine(gameDirectory.Path, "backup")));
    }

    [Theory]
    [InlineData(CompatibilityTrustStatus.Verified)]
    [InlineData(CompatibilityTrustStatus.Known)]
    public void Confirm_NonUnverifiedPlan_DoesNotRequireAdditionalConfirmation(
        CompatibilityTrustStatus trustStatus)
    {
        var planResult = CreateReadyPlan(
            Path.Combine(Path.GetTempPath(), "unused-game"),
            trustStatus,
            "file.dll");
        var service = new InstallConfirmationService();

        var result = service.Confirm(
            planResult,
            new InstallConfirmationDecision(
                ConfirmInstallation: true,
                ConfirmUnverifiedCompatibility: false));

        Assert.Equal(InstallConfirmationStatus.Confirmed, result.Status);
        Assert.False(planResult.Plan!.RequiresUnverifiedConfirmation);
    }

    [Theory]
    [InlineData(false, false, InstallConfirmationStatus.InstallationNotConfirmed)]
    [InlineData(false, true, InstallConfirmationStatus.InstallationNotConfirmed)]
    [InlineData(true, false, InstallConfirmationStatus.UnverifiedWarningNotConfirmed)]
    [InlineData(true, true, InstallConfirmationStatus.Confirmed)]
    public void Confirm_UnverifiedPlan_RequiresBothConfirmations(
        bool confirmInstallation,
        bool confirmUnverified,
        InstallConfirmationStatus expectedStatus)
    {
        var planResult = CreateReadyPlan(
            Path.Combine(Path.GetTempPath(), "unused-game"),
            CompatibilityTrustStatus.Unverified,
            "file.dll");
        var service = new InstallConfirmationService();

        var result = service.Confirm(
            planResult,
            new InstallConfirmationDecision(confirmInstallation, confirmUnverified));

        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal(expectedStatus == InstallConfirmationStatus.Confirmed, result.IsConfirmed);
        Assert.Same(planResult.Plan, result.Plan);
        if (expectedStatus == InstallConfirmationStatus.Confirmed)
        {
            Assert.Contains("Unverified", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        else if (expectedStatus == InstallConfirmationStatus.UnverifiedWarningNotConfirmed)
        {
            Assert.Contains("Unverified", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("дополнительное подтверждение", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.Contains("не получено", result.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Confirm_RejectedUnverifiedPlan_DoesNotModifyFilesOrCreateBackup()
    {
        using var gameDirectory = new TemporaryDirectory();
        WriteFile(gameDirectory.Path, "file.dll", "original");
        var before = SnapshotDirectory(gameDirectory.Path);
        var planResult = CreateReadyPlan(
            gameDirectory.Path,
            CompatibilityTrustStatus.Unverified,
            "file.dll");
        var service = new InstallConfirmationService();

        var missingWarning = service.Confirm(
            planResult,
            new InstallConfirmationDecision(
                ConfirmInstallation: true,
                ConfirmUnverifiedCompatibility: false));
        var missingInstallation = service.Confirm(
            planResult,
            new InstallConfirmationDecision(
                ConfirmInstallation: false,
                ConfirmUnverifiedCompatibility: true));

        Assert.Equal(InstallConfirmationStatus.UnverifiedWarningNotConfirmed, missingWarning.Status);
        Assert.Equal(InstallConfirmationStatus.InstallationNotConfirmed, missingInstallation.Status);
        Assert.Equal(before, SnapshotDirectory(gameDirectory.Path));
        Assert.False(Directory.Exists(Path.Combine(gameDirectory.Path, "backup")));
    }

    [Theory]
    [InlineData(InstallPlanStatus.TargetConflict)]
    [InlineData(InstallPlanStatus.InvalidStaging)]
    [InlineData(InstallPlanStatus.InvalidDownload)]
    public void Confirm_FailedPlan_ReturnsInvalidPlan(InstallPlanStatus status)
    {
        var service = new InstallConfirmationService();
        var failedResult = new InstallPlanResult(status, null, "План не готов.", []);

        var result = service.Confirm(
            failedResult,
            new InstallConfirmationDecision(
                ConfirmInstallation: true,
                ConfirmUnverifiedCompatibility: true));

        Assert.Equal(InstallConfirmationStatus.InvalidPlan, result.Status);
        Assert.False(result.IsConfirmed);
        Assert.Null(result.Plan);
        Assert.Contains("файлы не изменялись", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Confirm_ReadyStatusWithoutPlan_ReturnsInvalidPlan()
    {
        var service = new InstallConfirmationService();
        var malformedResult = new InstallPlanResult(InstallPlanStatus.Ready, null, "Нет плана.", []);

        var result = service.Confirm(
            malformedResult,
            new InstallConfirmationDecision(
                ConfirmInstallation: true,
                ConfirmUnverifiedCompatibility: true));

        Assert.Equal(InstallConfirmationStatus.InvalidPlan, result.Status);
        Assert.Null(result.Plan);
    }

    [Fact]
    public void Confirm_NullArguments_Throw()
    {
        var service = new InstallConfirmationService();
        var decision = new InstallConfirmationDecision(true, true);
        var planResult = CreateReadyPlan(
            Path.Combine(Path.GetTempPath(), "unused-game"),
            CompatibilityTrustStatus.Known,
            "file.dll");

        Assert.Throws<ArgumentNullException>(() => service.Confirm(null!, decision));
        Assert.Throws<ArgumentNullException>(() => service.Confirm(planResult, null!));
    }

    private static InstallPlanResult CreateReadyPlan(
        string gameDirectoryPath,
        CompatibilityTrustStatus trustStatus,
        string targetPath)
    {
        var targetFullPath = Path.Combine(
            gameDirectoryPath,
            targetPath.Replace('/', Path.DirectorySeparatorChar));
        var action = new InstallPlanAction(
            "copy-file",
            InstallScenarioOperation.CopyFile,
            "payload/file.dll",
            targetPath,
            targetFullPath,
            InstallScenarioBackupPolicy.IfExists,
            InstallPlanTargetState.ExistingFile,
            BackupRequired: true,
            StagedRelativePath: "payload/file.dll",
            StagedFileSizeBytes: 16,
            StagedFileSha256: new string('b', 64),
            Description: $"Скопировать «payload/file.dll» в «{targetPath}».");
        var warnings = trustStatus == CompatibilityTrustStatus.Unverified
            ? new[]
            {
                new InstallPlanWarning(
                    InstallPlanWarningCode.UnverifiedTrustStatus,
                    "Статус модификации Unverified: совместимость не подтверждена.")
            }
            : [];
        var plan = new InstallPlan(
            "Test Game",
            42,
            gameDirectoryPath,
            "1.1",
            "test-mod",
            "1.0.0",
            "Test Mod",
            "test-scenario",
            new string('a', 64),
            trustStatus,
            Path.Combine(Path.GetTempPath(), "unused-staging"),
            [action],
            warnings);
        return new InstallPlanResult(InstallPlanStatus.Ready, plan, "План готов.", []);
    }

    private static void WriteFile(string root, string relativePath, string content)
    {
        var fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, content);
    }

    private static string SnapshotDirectory(string root)
    {
        return string.Join(
            '\n',
            Directory
                .EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path => File.Exists(path)
                    ? $"{Path.GetRelativePath(root, path)}={File.ReadAllText(path)}"
                    : Path.GetRelativePath(root, path)));
    }
}

using System.Text;

namespace DualSenseHub.Core.Models;

/// <summary>
/// Outcome of validating a selected game, exact mod/version metadata, verified scenario,
/// and staged files before showing an installation plan.
/// </summary>
public enum InstallPlanStatus
{
    Ready,
    InvalidGame,
    InvalidMod,
    InvalidDownload,
    InvalidScenario,
    InvalidStaging,
    ModGameMismatch,
    ModVersionMismatch,
    TargetConflict,
    StorageError
}

/// <summary>
/// State of a target path in the game directory when the read-only plan is built.
/// A conflict is a blocking result and never appears in a ready plan.
/// </summary>
public enum InstallPlanTargetState
{
    Missing,
    ExistingFile
}

/// <summary>
/// Machine-readable category of a plan warning. Every warning is also returned as a
/// human-readable message in <see cref="InstallPlanWarning.Message"/>.
/// </summary>
public enum InstallPlanWarningCode
{
    UnverifiedTrustStatus,
    ArchiveHashNotVerified,
    GameVersionUnknown,
    SupportedGameVersionsMissing,
    GameVersionMismatch,
    GameVersionNotCheckable,
    KnownConflicts,
    ExistingFilesWillBeModified
}

public sealed record InstallPlanWarning(InstallPlanWarningCode Code, string Message);

/// <summary>
/// One exact future action in the plan. The plan itself never applies the action.
/// <see cref="ResolvedTargetPath"/> is the absolute path below the selected game directory
/// resolved without modifying the file system; <see cref="Description"/> is user-facing text.
/// </summary>
public sealed record InstallPlanAction(
    string ActionId,
    InstallScenarioOperation Operation,
    string? SourcePath,
    string TargetPath,
    string ResolvedTargetPath,
    InstallScenarioBackupPolicy BackupPolicy,
    InstallPlanTargetState TargetState,
    bool BackupRequired,
    string? StagedRelativePath,
    long? StagedFileSizeBytes,
    string? StagedFileSha256,
    string Description);

/// <summary>
/// Read-only installation plan built from a verified scenario and staged files.
/// It never changes game files, creates backups, or executes scenario actions.
/// Ordinary confirmation is always required before any future change; Unverified mods
/// additionally require explicit confirmation of the unverified-compatibility warning.
/// </summary>
public sealed record InstallPlan(
    string GameName,
    int SteamAppId,
    string GameInstallPath,
    string? InstalledGameVersion,
    string ModId,
    string ModVersion,
    string ModName,
    string ScenarioId,
    string ArchiveSha256,
    CompatibilityTrustStatus TrustStatus,
    string StagingDirectoryPath,
    IReadOnlyList<InstallPlanAction> Actions,
    IReadOnlyList<InstallPlanWarning> Warnings)
{
    public bool RequiresInstallationConfirmation => true;

    public bool RequiresUnverifiedConfirmation =>
        TrustStatus == CompatibilityTrustStatus.Unverified;

    /// <summary>
    /// Formats the exact actions, warnings, and confirmation requirements as a user-facing message.
    /// </summary>
    public string ToUserMessage()
    {
        var builder = new StringBuilder();
        builder.AppendLine(
            $"План установки модификации «{ModName}» (id {ModId}, версия {ModVersion}) для игры «{GameName}» (AppID {SteamAppId}).");
        builder.AppendLine($"Сценарий установки: {ScenarioId}.");
        builder.AppendLine($"SHA-256 архива: {ArchiveSha256}.");
        builder.AppendLine($"Папка игры: {GameInstallPath}");
        builder.AppendLine($"Версия игры: {InstalledGameVersion ?? "не указана"}.");
        builder.AppendLine($"Статус проверки: {TrustStatus}.");
        if (Warnings.Count > 0)
        {
            builder.AppendLine("Предупреждения:");
            foreach (var warning in Warnings)
            {
                builder.AppendLine($"- {warning.Message}");
            }
        }
        else
        {
            builder.AppendLine("Предупреждений нет.");
        }

        builder.AppendLine($"Действия ({Actions.Count}):");
        for (var index = 0; index < Actions.Count; index++)
        {
            builder.AppendLine($"{index + 1}. {Actions[index].Description}");
        }

        if (RequiresUnverifiedConfirmation)
        {
            builder.AppendLine(
                "Требуется дополнительное подтверждение предупреждения: статус Unverified означает, что совместимость не подтверждена.");
        }

        builder.AppendLine("Перед любым будущим изменением файлов требуется обычное подтверждение пользователя.");
        builder.Append("Игровые файлы не изменялись.");
        return builder.ToString();
    }
}

/// <summary>
/// Input for read-only plan construction. The scenario and trust status come from the exact
/// successful download result, while game and mod metadata identify the selected target.
/// </summary>
public sealed record InstallPlanRequest(
    Game? Game,
    Mod? Mod,
    ModArchiveDownloadResult? DownloadResult,
    ModArchiveStagingResult? StagingResult);

public sealed record InstallPlanResult(
    InstallPlanStatus Status,
    InstallPlan? Plan,
    string Message,
    IReadOnlyList<CompatibilityValidationIssue> Issues)
{
    public bool Succeeded => Status == InstallPlanStatus.Ready;
}

/// <summary>
/// Explicit user decision for a ready plan. <see cref="ConfirmInstallation"/> is the ordinary
/// confirmation required before any future file change. <see cref="ConfirmUnverifiedCompatibility"/>
/// is the separate additional confirmation required when the plan trust status is Unverified.
/// </summary>
public sealed record InstallConfirmationDecision(
    bool ConfirmInstallation,
    bool ConfirmUnverifiedCompatibility);

public enum InstallConfirmationStatus
{
    Confirmed,
    InvalidPlan,
    InstallationNotConfirmed,
    UnverifiedWarningNotConfirmed
}

public sealed record InstallConfirmationResult(
    InstallConfirmationStatus Status,
    InstallPlan? Plan,
    string Message)
{
    public bool IsConfirmed => Status == InstallConfirmationStatus.Confirmed;
}

namespace DualSenseHub.Core.Models;

/// <summary>
/// Contract constants for declarative installation scenarios (Phase 4).
/// Scenarios can only place or delete files; the format has no operations for executing files,
/// loading libraries, running shell commands, or following manual README instructions.
/// </summary>
public static class InstallScenarioContract
{
    public const int SupportedSchemaVersion = 1;
    public const int MaxActions = 256;
    public const int MaxIdentifierLength = 128;
    public const int MaxModIdLength = 128;
    public const int MaxModVersionLength = 128;
    public const int MaxDocumentBytes = 1024 * 1024;

    public const string CopyFileOperation = "copy_file";
    public const string DeleteFileOperation = "delete_file";

    public const string BackupIfExistsPolicy = "if_exists";
    public const string BackupRequiredPolicy = "required";

    public static IReadOnlyList<string> SupportedOperations { get; } =
        [CopyFileOperation, DeleteFileOperation];

    public static IReadOnlyList<string> SupportedBackupPolicies { get; } =
        [BackupIfExistsPolicy, BackupRequiredPolicy];
}

/// <summary>
/// Minimal allowlist of file operations available to declarative scenarios.
/// </summary>
public enum InstallScenarioOperation
{
    CopyFile,
    DeleteFile
}

/// <summary>
/// Backup requirement attached to every scenario action.
/// <see cref="IfExists"/> allows copying a new file without a backup and requires a backup when the target exists.
/// <see cref="Required"/> requires a backup of the existing target before deleting it.
/// </summary>
public enum InstallScenarioBackupPolicy
{
    IfExists,
    Required
}

/// <summary>
/// One declarative file action. <see cref="ActionId"/> is a stable key within the scenario;
/// operation history and backup records reference the action by scenario id, action id, and target path.
/// </summary>
public sealed record InstallScenarioAction(
    string ActionId,
    InstallScenarioOperation Operation,
    string? SourcePath,
    string TargetPath,
    InstallScenarioBackupPolicy BackupPolicy);

/// <summary>
/// Validated declarative installation scenario. Parsing and validation never modify files or start processes.
/// The parser returns <see cref="Actions"/> as a read-only collection; executors must still revalidate the
/// scenario before applying it because records can also be constructed without the parser.
/// </summary>
public sealed record InstallScenario(
    int SchemaVersion,
    string ScenarioId,
    string ModId,
    string ModVersion,
    IReadOnlyList<InstallScenarioAction> Actions);

public sealed record InstallScenarioValidationIssue(string Path, string Message);

public sealed record InstallScenarioParseResult(
    bool Succeeded,
    InstallScenario? Scenario,
    IReadOnlyList<InstallScenarioValidationIssue> Issues);

public enum InstallScenarioLookupStatus
{
    Found,
    NotFound,
    Invalid
}

/// <summary>
/// Result of loading a controlled install scenario from the local application catalog.
/// The scenario is always revalidated and tied to the exact mod id and mod version requested.
/// </summary>
public sealed record InstallScenarioLookupResult(
    InstallScenarioLookupStatus Status,
    InstallScenario? Scenario,
    IReadOnlyList<CompatibilityValidationIssue> Issues);

/// <summary>
/// Coherent snapshot of an install target read from one local catalog transaction:
/// exact mod version metadata, trust status, download URL, expected SHA-256, and revalidated scenario.
/// <see cref="DownloadUrl"/> is never derived from the mod page <c>SourceUrl</c>.
/// For the current mod version, missing top-level download/hash values may fall back to a matching
/// <c>versions</c> entry; for a historical version only that exact <c>versions</c> entry is used.
/// </summary>
public sealed record InstallTargetLookupResult(
    InstallScenarioLookupStatus Status,
    string? ModId,
    string? ModVersion,
    string? ModName,
    CompatibilityTrustStatus? TrustStatus,
    string? DownloadUrl,
    string? ExpectedSha256,
    InstallScenario? Scenario,
    IReadOnlyList<CompatibilityValidationIssue> Issues);

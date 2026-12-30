namespace DualSenseHub.Core.Models;

/// <summary>
/// Result of staging the files referenced by a controlled install scenario from an already
/// downloaded and validated archive into a unique temporary directory.
/// </summary>
public enum ModArchiveStagingStatus
{
    Succeeded,
    InvalidDownload,
    InvalidScenario,
    HashMismatch,
    ArchiveFormatUnsupported,
    ArchiveCorrupted,
    ArchiveTooManyEntries,
    ArchiveUncompressedTooLarge,
    UnsafeArchivePath,
    UnsupportedFileType,
    DuplicateArchivePath,
    PathConflict,
    SourceNotFound,
    ExtractionTooLarge,
    StorageError
}

/// <summary>
/// Mapping between one scenario action and its validated archive source and target.
/// <see cref="StagedRelativePath"/> is the validated relative path of the extracted file below
/// the staging directory. It normally equals <see cref="SourcePath"/>; the mapping keeps the
/// actual central-directory spelling separately.
/// </summary>
public sealed record StagedArchiveFile(
    string ActionId,
    string SourcePath,
    string TargetPath,
    string StagedRelativePath);

/// <summary>
/// Result of safely extracting scenario files into a temporary staging directory.
/// On success <see cref="StagingDirectoryPath"/> is owned by the caller and contains only files
/// referenced by <see cref="Files"/>; no game directory, backup, or install history is touched.
/// On any failure or cancellation no staging directory is left behind.
/// </summary>
public sealed record ModArchiveStagingResult(
    ModArchiveStagingStatus Status,
    string? StagingDirectoryPath,
    IReadOnlyList<StagedArchiveFile> Files,
    string Message,
    IReadOnlyList<CompatibilityValidationIssue> Issues)
{
    public bool Succeeded => Status == ModArchiveStagingStatus.Succeeded;
}

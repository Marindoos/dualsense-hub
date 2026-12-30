namespace DualSenseHub.Core.Models;

/// <summary>
/// Safety constants for downloading, validating, and staging mod archives (Phase 4).
/// Supported format: a single-disk, single-file, unencrypted standard ZIP archive using Store/Deflate
/// with a ZIP signature at offset zero and no ZIP64 end records. Archive entry paths and file types
/// are validated by the staging service before any file is extracted.
/// </summary>
public static class ModArchiveContract
{
    public const string SupportedArchiveFormat = "zip";

    /// <summary>
    /// Maximum archive download size: 512 MiB (536 870 912 bytes). Typical controller mod files
    /// are much smaller, while this still leaves room for large texture/audio packs without allowing
    /// unbounded temporary disk or bandwidth usage. The value is enforced while streaming, not after
    /// buffering. Configuration may lower this limit but not raise it.
    /// </summary>
    public const long MaxDownloadBytes = 512L * 1024 * 1024;

    /// <summary>
    /// Maximum total uncompressed size (2 GiB) expanded while validating ZIP entries to detect
    /// truncated/corrupt data and CRC mismatches. This prevents unbounded decompression of a
    /// malicious archive (decompression bomb) during validation; normal controller mods are far smaller.
    /// </summary>
    public const long MaxUncompressedValidationBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// Maximum total size (2 GiB) of the files extracted from an archive into a temporary staging
    /// directory for an install scenario. Configuration may lower this limit but not raise it;
    /// the limit is enforced both from declared entry sizes and while streaming extracted bytes.
    /// </summary>
    public const long MaxStagedExtractionBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>Limits checked before the ZIP central directory is loaded into memory.</summary>
    public const int MaxArchiveEntries = 20_000;

    public const long MaxCentralDirectoryBytes = 16L * 1024 * 1024;
}

public enum ModArchiveDownloadStatus
{
    Succeeded,
    NotFound,
    InvalidCatalog,
    Unsupported,
    DownloadTooLarge,
    HttpError,
    NetworkError,
    ArchiveFormatUnsupported,
    ArchiveCorrupted,
    ArchiveUncompressedTooLarge,
    HashMismatch,
    StorageError,
    ArchiveTooManyEntries
}

/// <summary>
/// Result of safely acquiring a mod archive into a temporary directory and validating it.
/// On success <see cref="ArchivePath"/> points to a temporary file owned by the caller;
/// on any failure or cancellation no temporary file is left behind.
/// <see cref="IsSha256Verified"/> is true only when the catalog provided an expected SHA-256 and it matched
/// the downloaded bytes; it is not a guarantee of archive safety and is false when no hash was known.
/// </summary>
public sealed record ModArchiveDownloadResult(
    ModArchiveDownloadStatus Status,
    string? ArchivePath,
    string? TemporaryDirectoryPath,
    long DownloadedBytes,
    string? ComputedSha256,
    string? ExpectedSha256,
    bool IsSha256Verified,
    CompatibilityTrustStatus? TrustStatus,
    InstallScenario? Scenario,
    string Message,
    IReadOnlyList<CompatibilityValidationIssue> Issues)
{
    public bool Succeeded => Status == ModArchiveDownloadStatus.Succeeded;
}

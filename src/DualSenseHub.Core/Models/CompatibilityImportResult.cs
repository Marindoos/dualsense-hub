namespace DualSenseHub.Core.Models;

/// <summary>
/// Validation or operational failure returned by a catalog import.
/// <see cref="TechnicalDetails"/> is optional diagnostics for logs and must not be shown in the UI.
/// </summary>
public sealed record CompatibilityValidationIssue(
    string Path,
    string Message,
    string? TechnicalDetails = null);

public sealed record CompatibilityImportResult(
    bool Succeeded,
    string? DatabaseVersion,
    int EntryCount,
    IReadOnlyList<CompatibilityValidationIssue> Issues);

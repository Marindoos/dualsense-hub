namespace DualSenseHub.Core.Models;

public sealed record CompatibilityValidationIssue(string Path, string Message);

public sealed record CompatibilityImportResult(
    bool Succeeded,
    string? DatabaseVersion,
    int EntryCount,
    IReadOnlyList<CompatibilityValidationIssue> Issues);

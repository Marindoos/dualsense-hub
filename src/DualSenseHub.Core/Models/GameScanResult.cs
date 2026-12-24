namespace DualSenseHub.Core.Models;

public sealed record GameScanIssue(string Location, string Message);

public sealed record GameScanResult(
    IReadOnlyList<Game> Games,
    IReadOnlyList<GameScanIssue> Issues,
    DateTimeOffset CompletedAt,
    IReadOnlyList<string>? FullyScannedLibraryPaths = null);

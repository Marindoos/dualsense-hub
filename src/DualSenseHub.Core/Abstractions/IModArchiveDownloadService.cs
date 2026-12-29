using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Abstractions;

/// <summary>
/// Safely downloads and validates a mod archive for an exact mod version whose controlled
/// install scenario exists in the local catalog. It never extracts into game directories,
/// never trusts an archive-provided scenario, and never uses the mod page SourceUrl as an archive link.
/// </summary>
public interface IModArchiveDownloadService
{
    Task<ModArchiveDownloadResult> DownloadAndValidateAsync(
        string modId,
        string modVersion,
        CancellationToken cancellationToken = default);
}

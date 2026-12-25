using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Abstractions;

public interface ICompatibilityCatalogImporter
{
    /// <summary>
    /// Validates a versioned compatibility catalog JSON document and atomically replaces
    /// the current catalog. Stale catalog entries are removed; game and catalog history are kept.
    /// Documents older than the current catalog or reusing a version with different content are rejected;
    /// re-importing an inactive version with the same content and SHA-256 reactivates it.
    /// </summary>
    Task<CompatibilityImportResult> ImportAsync(string json, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically restores the catalog version active immediately before the current one
    /// from its stored, integrity-checked payload, following the recorded activation link.
    /// </summary>
    Task<CompatibilityImportResult> RollbackToPreviousVersionAsync(CancellationToken cancellationToken = default);
}

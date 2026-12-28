namespace DualSenseHub.Core.Models;

/// <summary>
/// Shared size contract for newly imported compatibility catalog documents.
/// Stored catalog payloads restored by rollback are not subject to the new-import limit.
/// </summary>
public static class CompatibilityCatalogContract
{
    public const int MaxImportDocumentBytes = 16 * 1024 * 1024;
}

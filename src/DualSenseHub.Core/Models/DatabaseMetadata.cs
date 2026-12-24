namespace DualSenseHub.Core.Models;

public sealed class DatabaseMetadata
{
    public int Id { get; set; }
    public int SchemaVersion { get; set; }
    public string? CompatibilityCatalogVersion { get; set; }
    public DateTimeOffset? CatalogUpdatedAt { get; set; }
}

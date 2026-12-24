namespace DualSenseHub.Core.Models;

public sealed class Game
{
    public int Id { get; set; }
    public int SteamAppId { get; set; }
    public required string Name { get; set; }
    public required string InstallPath { get; set; }
    public string? InstalledVersion { get; set; }
    public required string DiscoverySource { get; set; }
    public DateTimeOffset LastScannedAt { get; set; }
    public bool IsInstalled { get; set; } = true;
}

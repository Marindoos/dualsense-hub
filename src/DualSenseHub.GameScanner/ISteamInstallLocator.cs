namespace DualSenseHub.GameScanner;

public interface ISteamInstallLocator
{
    IReadOnlyList<string> FindInstallations();
}

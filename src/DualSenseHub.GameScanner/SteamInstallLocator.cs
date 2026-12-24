using Microsoft.Win32;

namespace DualSenseHub.GameScanner;

public sealed class SteamInstallLocator : ISteamInstallLocator
{
    public IReadOnlyList<string> FindInstallations()
    {
        var candidates = new List<string>();

        if (!OperatingSystem.IsWindows())
        {
            return candidates;
        }

        TryAddRegistryPath(candidates, Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
        TryAddRegistryPath(candidates, Registry.CurrentUser, @"Software\Valve\Steam", "SteamExe");
        TryAddRegistryPath(candidates, Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");

        AddIfExists(candidates, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
        AddIfExists(candidates, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"));
        AddIfExists(candidates, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Steam"));

        return candidates
            .Select(NormalizeInstallPath)
            .Where(path => path is not null)
            .Select(path => path!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void TryAddRegistryPath(List<string> paths, RegistryKey root, string subKey, string valueName)
    {
        try
        {
            using var key = root.OpenSubKey(subKey);
            if (key?.GetValue(valueName) is string value)
            {
                AddIfExists(paths, value);
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Registry access may be restricted; filesystem candidates remain available.
        }
        catch (System.Security.SecurityException)
        {
            // Registry access may be restricted; filesystem candidates remain available.
        }
    }

    private static void AddIfExists(List<string> paths, string? candidate)
    {
        if (!string.IsNullOrWhiteSpace(candidate))
        {
            paths.Add(candidate);
        }
    }

    private static string? NormalizeInstallPath(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        var path = candidate.Trim().Trim('"');
        if (path.EndsWith("steam.exe", StringComparison.OrdinalIgnoreCase))
        {
            path = Path.GetDirectoryName(path) ?? path;
        }

        return Directory.Exists(path) ? Path.GetFullPath(path) : null;
    }
}

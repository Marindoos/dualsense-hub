using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;

namespace DualSenseHub.GameScanner;

public sealed class SteamGameScanner(ISteamInstallLocator installLocator) : IGameScanner
{
    public async Task<GameScanResult> ScanAsync(CancellationToken cancellationToken = default)
    {
        var issues = new List<GameScanIssue>();
        var games = new Dictionary<int, Game>();
        var fullyScannedLibraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var steamInstallations = installLocator.FindInstallations();

        if (steamInstallations.Count == 0)
        {
            issues.Add(new GameScanIssue("Steam", "Steam не найден. Проверьте путь установки Steam."));
            return new GameScanResult([], issues, DateTimeOffset.UtcNow, []);
        }

        foreach (var steamRoot in steamInstallations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var libraries = await ReadLibrariesAsync(steamRoot, issues, cancellationToken);

            foreach (var library in libraries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ReadLibraryGamesAsync(library, games, fullyScannedLibraries, issues, cancellationToken);
            }
        }

        return new GameScanResult(
            games.Values.OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            issues,
            DateTimeOffset.UtcNow,
            fullyScannedLibraries.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static async Task<IReadOnlyList<string>> ReadLibrariesAsync(
        string steamRoot,
        ICollection<GameScanIssue> issues,
        CancellationToken cancellationToken)
    {
        var root = TryNormalizePath(steamRoot);
        if (root is null)
        {
            issues.Add(new GameScanIssue(steamRoot, "Некорректный путь установки Steam."));
            return [];
        }

        var libraries = new List<string> { root };
        var vdfPath = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdfPath))
        {
            issues.Add(new GameScanIssue(vdfPath, "Файл библиотек Steam не найден; проверяется только основная библиотека."));
            return libraries;
        }

        string text;
        try
        {
            text = await File.ReadAllTextAsync(vdfPath, cancellationToken);
        }
        catch (Exception exception) when (IsExpectedScanException(exception))
        {
            issues.Add(new GameScanIssue(vdfPath, $"Не удалось прочитать список библиотек Steam: {exception.Message}"));
            return libraries;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            issues.Add(new GameScanIssue(vdfPath, "Файл libraryfolders.vdf пуст; проверяется только основная библиотека."));
            return libraries;
        }

        Dictionary<string, object?> rootObject;
        try
        {
            rootObject = VdfParser.Parse(text);
        }
        catch (Exception exception) when (IsExpectedScanException(exception))
        {
            issues.Add(new GameScanIssue(vdfPath, $"Не удалось разобрать список библиотек Steam: {exception.Message}"));
            return libraries;
        }

        if (!rootObject.TryGetValue("libraryfolders", out var foldersValue)
            || foldersValue is not Dictionary<string, object?> folders)
        {
            issues.Add(new GameScanIssue(
                vdfPath,
                "Файл libraryfolders.vdf не содержит ожидаемого корневого ключа \"libraryfolders\"; проверяется только основная библиотека."));
            return libraries;
        }

        if (folders.Count == 0)
        {
            issues.Add(new GameScanIssue(vdfPath, "Файл libraryfolders.vdf не содержит ни одной библиотеки; проверяется только основная библиотека."));
            return libraries;
        }

        foreach (var folder in folders.Values)
        {
            var path = folder switch
            {
                string legacyPath => legacyPath,
                Dictionary<string, object?> details when details.TryGetValue("path", out var pathValue) => pathValue as string,
                _ => null
            };

            if (string.IsNullOrWhiteSpace(path))
            {
                issues.Add(new GameScanIssue(vdfPath, "Запись библиотеки Steam не содержит пути и пропущена."));
                continue;
            }

            var normalizedPath = TryNormalizePath(path);
            if (normalizedPath is null)
            {
                issues.Add(new GameScanIssue(path, "Некорректный путь библиотеки Steam."));
                continue;
            }

            if (!Directory.Exists(normalizedPath))
            {
                issues.Add(new GameScanIssue(normalizedPath, "Библиотека Steam недоступна: папка не найдена."));
                continue;
            }

            libraries.Add(normalizedPath);
        }

        return libraries.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static async Task ReadLibraryGamesAsync(
        string libraryPath,
        IDictionary<int, Game> games,
        ISet<string> fullyScannedLibraries,
        ICollection<GameScanIssue> issues,
        CancellationToken cancellationToken)
    {
        var steamAppsPath = Path.Combine(libraryPath, "steamapps");
        if (!Directory.Exists(steamAppsPath))
        {
            issues.Add(new GameScanIssue(libraryPath, "Библиотека Steam недоступна: не найдена папка steamapps."));
            return;
        }

        IEnumerable<string> manifests;
        try
        {
            manifests = Directory.EnumerateFiles(steamAppsPath, "appmanifest_*.acf", SearchOption.TopDirectoryOnly).ToArray();
        }
        catch (Exception exception) when (IsExpectedScanException(exception))
        {
            issues.Add(new GameScanIssue(steamAppsPath, $"Не удалось просканировать библиотеку: {exception.Message}"));
            return;
        }

        var libraryScannedSuccessfully = true;
        foreach (var manifestPath in manifests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var text = await File.ReadAllTextAsync(manifestPath, cancellationToken);
                var manifest = VdfParser.Parse(text);
                if (!manifest.TryGetValue("AppState", out var appValue) || appValue is not Dictionary<string, object?> app)
                {
                    throw new FormatException("В manifest отсутствует объект AppState.");
                }

                var appIdText = GetString(app, "appid");
                var name = GetString(app, "name");
                var installDirectory = GetString(app, "installdir");
                if (!int.TryParse(appIdText, out var appId) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(installDirectory))
                {
                    throw new FormatException("В manifest отсутствуют корректные AppID, название или installdir.");
                }

                var installPath = ResolveInstallPath(steamAppsPath, installDirectory);

                if (!Directory.Exists(installPath))
                {
                    issues.Add(new GameScanIssue(manifestPath, $"Папка игры не найдена: {installPath}"));
                    libraryScannedSuccessfully = false;
                    continue;
                }

                games.TryAdd(appId, new Game
                {
                    SteamAppId = appId,
                    Name = name,
                    InstallPath = installPath,
                    InstalledVersion = GameVersionFormat.FormatSteamBuildId(GetString(app, "buildid")),
                    DiscoverySource = "Steam",
                    LastScannedAt = DateTimeOffset.UtcNow,
                    IsInstalled = true
                });
            }
            catch (Exception exception) when (IsExpectedScanException(exception))
            {
                issues.Add(new GameScanIssue(manifestPath, $"Manifest игры пропущен: {exception.Message}"));
                libraryScannedSuccessfully = false;
            }
        }

        if (libraryScannedSuccessfully)
        {
            fullyScannedLibraries.Add(Path.GetFullPath(libraryPath));
        }
    }

    private static string ResolveInstallPath(string steamAppsPath, string installDirectory)
    {
        var commonPath = Path.GetFullPath(Path.Combine(steamAppsPath, "common"));
        string installPath;
        try
        {
            installPath = Path.GetFullPath(Path.Combine(commonPath, installDirectory));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new FormatException("Некорректный путь installdir в manifest.", exception);
        }

        if (!IsWithinDirectory(installPath, commonPath))
        {
            throw new FormatException("Путь installdir выходит за пределы папки common.");
        }

        return installPath;
    }

    private static string? TryNormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsExpectedScanException(Exception exception)
    {
        return exception is IOException
            or UnauthorizedAccessException
            or FormatException
            or ArgumentException
            or NotSupportedException
            or System.Security.SecurityException;
    }

    private static string? GetString(IReadOnlyDictionary<string, object?> values, string key)
    {
        return values.TryGetValue(key, out var value) ? value as string : null;
    }

    private static bool IsWithinDirectory(string candidate, string parent)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(parent), candidate);
        return !Path.IsPathRooted(relative)
            && relative != ".."
            && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            && !relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal);
    }
}

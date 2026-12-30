using DualSenseHub.GameScanner;

namespace DualSenseHub.GameScanner.Tests;

public sealed class SteamGameScannerTests
{
    [Fact]
    public async Task ScanAsync_FindsGamesAcrossLibrariesAndRemovesDuplicates()
    {
        using var fixture = new SteamFixture();
        var secondaryLibrary = fixture.CreateLibrary("secondary");
        fixture.WriteLibraryFolders(secondaryLibrary);
        fixture.WriteManifest(fixture.Root, 100, "Alpha Game", "Alpha", "12345");
        fixture.WriteManifest(secondaryLibrary, 200, "Beta Game", "Beta", "23456");
        fixture.WriteManifest(secondaryLibrary, 100, "Alpha Game", "Alpha", "12345");

        var scanner = new SteamGameScanner(new FixedSteamLocator(fixture.Root));
        var result = await scanner.ScanAsync();

        Assert.Equal(2, result.Games.Count);
        Assert.Contains(result.Games, game => game.SteamAppId == 100 && game.Name == "Alpha Game");
        Assert.Contains(result.Games, game => game.SteamAppId == 200 && game.Name == "Beta Game");
        Assert.Contains(result.Games, game => game.SteamAppId == 100 && game.InstalledVersion == "build:12345");
        Assert.Contains(result.Games, game => game.SteamAppId == 200 && game.InstalledVersion == "build:23456");
        Assert.All(result.Games, game => Assert.Equal("Steam", game.DiscoverySource));
        Assert.Empty(result.Issues);
        Assert.Equal(2, result.FullyScannedLibraryPaths!.Count);
        Assert.All(result.Games, game => Assert.True(game.IsInstalled));
    }

    [Fact]
    public async Task ScanAsync_RecordsSteamBuildIdWithExplicitBuildPrefix()
    {
        using var fixture = new SteamFixture();
        fixture.WriteLibraryFolders();
        fixture.WriteManifest(fixture.Root, 100, "Build Game", "Build", "14523678");

        var result = await new SteamGameScanner(new FixedSteamLocator(fixture.Root)).ScanAsync();

        var game = Assert.Single(result.Games);
        Assert.Equal("build:14523678", game.InstalledVersion);
    }

    [Fact]
    public async Task ScanAsync_SkipsDamagedManifestAndKeepsValidGames()
    {
        using var fixture = new SteamFixture();
        fixture.WriteLibraryFolders();
        fixture.WriteManifest(fixture.Root, 300, "Valid Game", "Valid", "34567");
        var steamAppsPath = Path.Combine(fixture.Root, "steamapps");
        await File.WriteAllTextAsync(Path.Combine(steamAppsPath, "appmanifest_400.acf"), "\"AppState\" { \"appid\" \"400\"");

        var result = await new SteamGameScanner(new FixedSteamLocator(fixture.Root)).ScanAsync();

        Assert.Single(result.Games);
        Assert.Equal(300, result.Games[0].SteamAppId);
        Assert.True(result.Games[0].IsInstalled);
        Assert.Contains(result.Issues, issue => issue.Location.Contains("appmanifest_400.acf", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(result.FullyScannedLibraryPaths!);
    }

    [Fact]
    public async Task ScanAsync_ReportsUnavailableLibraryAndScansRemainingLibraries()
    {
        using var fixture = new SteamFixture();
        var secondaryLibrary = fixture.CreateLibrary("secondary");
        var missingLibrary = Path.Combine(fixture.Root, "missing-library");
        fixture.WriteLibraryFolders(secondaryLibrary, missingLibrary);
        fixture.WriteManifest(fixture.Root, 100, "Root Game", "Root", "100");
        fixture.WriteManifest(secondaryLibrary, 200, "Secondary Game", "Secondary", "200");

        var result = await new SteamGameScanner(new FixedSteamLocator(fixture.Root)).ScanAsync();

        Assert.Equal(2, result.Games.Count);
        Assert.Contains(result.Issues, issue => string.Equals(issue.Location, missingLibrary, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.FullyScannedLibraryPaths!, path => string.Equals(path, Path.GetFullPath(fixture.Root), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.FullyScannedLibraryPaths!, path => string.Equals(path, Path.GetFullPath(secondaryLibrary), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.FullyScannedLibraryPaths!, path => string.Equals(path, missingLibrary, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ScanAsync_ReportsEmptyLibraryFoldersAndScansRootLibrary()
    {
        using var fixture = new SteamFixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "steamapps", "libraryfolders.vdf"), " \r\n\t");
        fixture.WriteManifest(fixture.Root, 100, "Root Game", "Root", "100");

        var result = await new SteamGameScanner(new FixedSteamLocator(fixture.Root)).ScanAsync();

        var game = Assert.Single(result.Games);
        Assert.Equal(100, game.SteamAppId);
        var issue = Assert.Single(result.Issues);
        Assert.EndsWith("libraryfolders.vdf", issue.Location, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("пуст", issue.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(result.FullyScannedLibraryPaths!, path => string.Equals(path, Path.GetFullPath(fixture.Root), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ScanAsync_ReportsLibraryFoldersWithoutExpectedRootKey()
    {
        using var fixture = new SteamFixture();
        var vdfPath = Path.Combine(fixture.Root, "steamapps", "libraryfolders.vdf");
        await File.WriteAllTextAsync(vdfPath, "\"somethingElse\" { \"0\" { \"path\" \"C:\\\\Steam\" } }");
        fixture.WriteManifest(fixture.Root, 100, "Root Game", "Root", "100");

        var result = await new SteamGameScanner(new FixedSteamLocator(fixture.Root)).ScanAsync();

        Assert.Single(result.Games);
        var issue = Assert.Single(result.Issues);
        Assert.Equal(vdfPath, issue.Location);
        Assert.Contains("libraryfolders", issue.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ScanAsync_SkipsManifestWithNulInInstallDirectoryAndContinues()
    {
        using var fixture = new SteamFixture();
        fixture.WriteLibraryFolders();
        fixture.WriteManifest(fixture.Root, 300, "Valid Game", "Valid", "34567");
        var manifestPath = Path.Combine(fixture.Root, "steamapps", "appmanifest_500.acf");
        await File.WriteAllTextAsync(
            manifestPath,
            "\"AppState\" { \"appid\" \"500\" \"name\" \"Broken Path\" \"installdir\" \"Bad\0Path\" \"buildid\" \"1\" }");

        var result = await new SteamGameScanner(new FixedSteamLocator(fixture.Root)).ScanAsync();

        var game = Assert.Single(result.Games);
        Assert.Equal(300, game.SteamAppId);
        var issue = Assert.Single(result.Issues);
        Assert.Equal(manifestPath, issue.Location);
        Assert.Contains("installdir", issue.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(result.FullyScannedLibraryPaths!);
    }

    [Fact]
    public async Task ScanAsync_WhenSteamIsNotFound_ReturnsAnIssue()
    {
        var result = await new SteamGameScanner(new FixedSteamLocator()).ScanAsync();

        Assert.Empty(result.Games);
        Assert.Contains(result.Issues, issue => issue.Location == "Steam");
    }

    private sealed class FixedSteamLocator(params string[] paths) : ISteamInstallLocator
    {
        public IReadOnlyList<string> FindInstallations() => paths;
    }

    private sealed class SteamFixture : IDisposable
    {
        public SteamFixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "DualSenseHub.SteamTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(Root, "steamapps"));
        }

        public string Root { get; }

        public string CreateLibrary(string name)
        {
            var path = Path.Combine(Root, name);
            Directory.CreateDirectory(Path.Combine(path, "steamapps"));
            return path;
        }

        public void WriteLibraryFolders(params string[] libraries)
        {
            var entries = new[] { Root }.Concat(libraries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var body = string.Join(Environment.NewLine, entries.Select((path, index) =>
                $"\t\"{index}\" {{ \"path\" \"{EscapeVdfPath(path)}\" \"label\" \"\" }}"));
            File.WriteAllText(Path.Combine(Root, "steamapps", "libraryfolders.vdf"),
                $"\"libraryfolders\" {{ {Environment.NewLine}{body}{Environment.NewLine}}}");
        }

        public void WriteManifest(string library, int appId, string name, string installDirectory, string buildId)
        {
            var steamAppsPath = Path.Combine(library, "steamapps");
            var commonPath = Path.Combine(steamAppsPath, "common", installDirectory);
            Directory.CreateDirectory(commonPath);
            var manifest = $"\"AppState\" {{ \"appid\" \"{appId}\" \"name\" \"{name}\" \"installdir\" \"{installDirectory}\" \"buildid\" \"{buildId}\" }}";
            File.WriteAllText(Path.Combine(steamAppsPath, $"appmanifest_{appId}.acf"), manifest);
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }

        }

        private static string EscapeVdfPath(string path) => path.Replace("\\", "\\\\", StringComparison.Ordinal);
    }
}

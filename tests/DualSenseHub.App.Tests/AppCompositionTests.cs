using System.IO;
using System.Runtime.ExceptionServices;
using DualSenseHub.App.Services;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using DualSenseHub.Database;
using DualSenseHub.ModSearch;
using Serilog;

namespace DualSenseHub.App.Tests;

public sealed class AppCompositionTests
{
    [Fact]
    public void Compose_RegistersModSearchServiceWithGitHubAndNexusProviders()
    {
        var databasePath = Path.Combine(
            Path.GetTempPath(),
            $"dualsensehub-composition-{Guid.NewGuid():N}.db");
        using var logger = new LoggerConfiguration().CreateLogger();

        using var services = AppComposition.Compose(DatabaseOptions.Create(databasePath), logger);

        Assert.IsType<ModSearchService>(services.SearchService);
        Assert.Equal(2, services.SearchProviders.Count);
        var github = Assert.IsType<GitHubModSearchProvider>(services.SearchProviders[0]);
        Assert.Equal("github", github.SourceId);
        Assert.Equal("GitHub", github.DisplayName);
        var nexus = Assert.IsType<NexusModsSearchProvider>(services.SearchProviders[1]);
        Assert.Equal("nexusmods", nexus.SourceId);
        Assert.Equal("Nexus Mods", nexus.DisplayName);
        Assert.NotNull(services.ViewModel);
        Assert.False(services.ViewModel.SearchCommand.CanExecute(null));
    }

    [Fact]
    public async Task Compose_WithInjectedProviderWiresModSearchServiceIntoViewModelAndOpensOriginalPage()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            $"dualsensehub-composition-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var options = DatabaseOptions.Create(Path.Combine(directory, "test.db"));
            await DatabaseInitializer.InitializeAsync(options);
            var provider = new StubModSearchProvider();
            var launcher = new FakeExternalLinkLauncher();
            using var logger = new LoggerConfiguration().CreateLogger();
            using var services = AppComposition.Compose(
                options,
                logger,
                searchProviders: [provider],
                linkLauncher: launcher);

            RunOnSta(() =>
            {
                services.ViewModel.SelectedGame = new Game
                {
                    SteamAppId = 1145360,
                    Name = "Hades",
                    InstallPath = @"C:\Games\Hades",
                    InstalledVersion = "1",
                    DiscoverySource = "Steam",
                    LastScannedAt = DateTimeOffset.UtcNow,
                    IsInstalled = true
                };
                services.ViewModel.CompatibilityLoadTask.GetAwaiter().GetResult();
                Assert.True(services.ViewModel.SearchCommand.CanExecute(null));

                services.ViewModel.SearchCommand.Execute(null);
                services.ViewModel.SearchTask.GetAwaiter().GetResult();

                var result = Assert.Single(services.ViewModel.SearchResults);
                Assert.Equal("github", result.SourceId);
                Assert.Equal("github:1", result.StableId);
                Assert.Equal(CompatibilityTrustStatus.Unverified, result.TrustStatus);
                Assert.False(services.ViewModel.IsSearching);
                Assert.Contains(services.ViewModel.SearchSources, source => source.SourceId == "github");

                result.OpenSourcePageCommand.Execute(null);
            });

            Assert.Equal([provider.SourceUrl], launcher.OpenedUrls);
            Assert.Equal(1, provider.CallCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ExternalLinkLauncher_RejectsNonHttpUrlsAndUserInfo()
    {
        var launcher = new ExternalLinkLauncher();

        Assert.False(launcher.TryOpen("file:///C:/mods/archive.zip"));
        Assert.False(launcher.TryOpen("javascript:alert(1)"));
        Assert.False(launcher.TryOpen("ftp://example.test/mod"));
        Assert.False(launcher.TryOpen("https://user:pass@example.test/mod"));
        Assert.False(launcher.TryOpen("not a url"));
    }

    private static void RunOnSta(Action action)
    {
        ExceptionDispatchInfo? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                captured = ExceptionDispatchInfo.Capture(exception);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        captured?.Throw();
    }

    private sealed class StubModSearchProvider : IModSearchProvider
    {
        public string SourceId => "github";
        public string DisplayName => "GitHub";
        public string SourceUrl => "https://github.com/owner/repo";
        public int CallCount { get; private set; }

        public Task<ModSearchProviderResult> SearchAsync(
            ModSearchRequest request,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(new ModSearchProviderResult(
            [
                new ModSearchCandidate
                {
                    StableId = "github:1",
                    Title = "Hades DualSense Mod",
                    SourceUrl = SourceUrl
                }
            ]));
        }
    }

    private sealed class FakeExternalLinkLauncher : IExternalLinkLauncher
    {
        private readonly List<string> _openedUrls = [];

        public IReadOnlyList<string> OpenedUrls => _openedUrls.ToArray();

        public bool TryOpen(string url)
        {
            _openedUrls.Add(url);
            return true;
        }
    }
}

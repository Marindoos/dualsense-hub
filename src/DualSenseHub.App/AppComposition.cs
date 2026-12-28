using System.Net.Http;
using DualSenseHub.App.Services;
using DualSenseHub.App.ViewModels;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.ModSearch;
using Microsoft.EntityFrameworkCore;
using Serilog;
using DualSenseHub.Database;
using DualSenseHub.GameScanner;
using DualSenseHub.ModInstaller;

namespace DualSenseHub.App;

/// <summary>
/// Application-lifetime services created by the composition root.
/// Disposing the container releases the HTTP clients used by external search providers.
/// </summary>
public sealed class AppServices : IDisposable
{
    private readonly HttpClient? _gitHubHttpClient;
    private readonly HttpClient? _nexusModsHttpClient;

    internal AppServices(
        MainWindowViewModel viewModel,
        IModSearchService searchService,
        IReadOnlyList<IModSearchProvider> searchProviders,
        IInstallScenarioCatalog installScenarioCatalog,
        HttpClient? gitHubHttpClient,
        HttpClient? nexusModsHttpClient)
    {
        ViewModel = viewModel;
        SearchService = searchService;
        SearchProviders = searchProviders;
        InstallScenarioCatalog = installScenarioCatalog;
        _gitHubHttpClient = gitHubHttpClient;
        _nexusModsHttpClient = nexusModsHttpClient;
    }

    public MainWindowViewModel ViewModel { get; }
    public IModSearchService SearchService { get; }
    public IReadOnlyList<IModSearchProvider> SearchProviders { get; }
    public IInstallScenarioCatalog InstallScenarioCatalog { get; }

    public void Dispose()
    {
        _gitHubHttpClient?.Dispose();
        _nexusModsHttpClient?.Dispose();
    }
}

/// <summary>
/// Builds the WPF application dependency graph. Search uses the local compatibility catalog,
/// the official GitHub API and the official Nexus Mods API. No API key is bundled or stored;
/// Nexus Mods uses <see cref="NexusModsSearchProvider.CreateHttpClient"/> so redirects and cookies
/// are disabled for any future optional personal key.
/// </summary>
public static class AppComposition
{
    public static AppServices Compose(
        DbContextOptions<HubDbContext> databaseOptions,
        ILogger logger,
        IReadOnlyList<IModSearchProvider>? searchProviders = null,
        IExternalLinkLauncher? linkLauncher = null,
        ICompatibilityFilePicker? compatibilityFilePicker = null)
    {
        ArgumentNullException.ThrowIfNull(databaseOptions);
        ArgumentNullException.ThrowIfNull(logger);

        var compatibilityRepository = new CompatibilityRepository(databaseOptions);
        var installScenarioValidator = new InstallScenarioValidator();
        var installScenarioCatalog = new InstallScenarioCatalog(databaseOptions, installScenarioValidator);
        HttpClient? gitHubHttpClient = null;
        HttpClient? nexusModsHttpClient = null;
        IReadOnlyList<IModSearchProvider> providers;
        if (searchProviders is null)
        {
            gitHubHttpClient = new HttpClient
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            nexusModsHttpClient = NexusModsSearchProvider.CreateHttpClient();
            providers =
            [
                new GitHubModSearchProvider(gitHubHttpClient),
                new NexusModsSearchProvider(
                    nexusModsHttpClient,
                    new NexusModsSearchOptions())
            ];
        }
        else
        {
            providers = searchProviders.ToArray();
        }

        var searchService = new ModSearchService(compatibilityRepository, providers);
        var viewModel = new MainWindowViewModel(
            new SteamGameScanner(new SteamInstallLocator()),
            new GameRepository(databaseOptions),
            compatibilityRepository,
            new CompatibilityCatalogImporter(databaseOptions, installScenarioValidator),
            compatibilityFilePicker ?? new CompatibilityFilePicker(),
            searchService,
            linkLauncher ?? new ExternalLinkLauncher(),
            logger);
        return new AppServices(
            viewModel,
            searchService,
            providers,
            installScenarioCatalog,
            gitHubHttpClient,
            nexusModsHttpClient);
    }
}

using System.IO;
using System.Windows;
using DualSenseHub.App.Services;
using DualSenseHub.App.ViewModels;
using DualSenseHub.Database;
using DualSenseHub.GameScanner;
using Serilog;

namespace DualSenseHub.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var dataDirectory = ResolveDataDirectory();
        Directory.CreateDirectory(dataDirectory);
        Directory.CreateDirectory(Path.Combine(dataDirectory, "logs"));
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(dataDirectory, "logs", "dual-sense-hub-.log"), rollingInterval: RollingInterval.Day)
            .CreateLogger();

        try
        {
            var databasePath = Path.Combine(dataDirectory, "DualSenseHub.db");
            var options = DatabaseOptions.Create(databasePath);
            await DatabaseInitializer.InitializeAsync(options);

            var viewModel = new MainWindowViewModel(
                new SteamGameScanner(new SteamInstallLocator()),
                new GameRepository(options),
                new CompatibilityRepository(options),
                new CompatibilityCatalogImporter(options),
                new CompatibilityFilePicker(),
                Log.Logger);
            await viewModel.LoadAsync();

            MainWindow = new MainWindow { DataContext = viewModel };
            MainWindow.Show();
            Log.Information("DualSense Hub started");
        }
        catch (Exception exception)
        {
            Log.Fatal(exception, "Application startup failed");
            MessageBox.Show(
                "Не удалось запустить DualSense Hub. Подробности записаны в журнал.",
                "Ошибка запуска",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Information("DualSense Hub stopped");
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    private static string ResolveDataDirectory()
    {
        // Optional override for isolated development/manual verification launcher runs.
        var overrideDirectory = Environment.GetEnvironmentVariable("DUALSENSEHUB_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            return Path.GetFullPath(overrideDirectory);
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DualSenseHub");
    }
}

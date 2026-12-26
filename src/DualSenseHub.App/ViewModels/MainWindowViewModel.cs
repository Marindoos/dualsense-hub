using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using DualSenseHub.App.Services;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using Serilog;

namespace DualSenseHub.App.ViewModels;

public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private readonly IGameScanner _scanner;
    private readonly IGameRepository _repository;
    private readonly ICompatibilityRepository _compatibilityRepository;
    private readonly ICompatibilityCatalogImporter _catalogImporter;
    private readonly ICompatibilityFilePicker _filePicker;
    private readonly ILogger _logger;
    private string _searchText = string.Empty;
    private string _status = "Готово к сканированию Steam.";
    private string _importStatus = "Импорт локального JSON-каталога ещё не выполнялся.";
    private bool _isBusy;
    private bool _isImporting;
    private Game? _selectedGame;
    private bool _isReplacingGames;
    private CancellationTokenSource? _compatibilityLoadCts;
    private long _compatibilityLoadVersion;
    private bool _isCompatibilityLoading;
    private bool _compatibilityHasError;
    private bool _isCompatibilityEmpty;
    private string _compatibilityMessage =
        "Выберите игру в списке, чтобы посмотреть сведения о совместимости.";

    public MainWindowViewModel(
        IGameScanner scanner,
        IGameRepository repository,
        ICompatibilityRepository compatibilityRepository,
        ICompatibilityCatalogImporter catalogImporter,
        ICompatibilityFilePicker filePicker,
        ILogger logger)
    {
        _scanner = scanner;
        _repository = repository;
        _compatibilityRepository = compatibilityRepository;
        _catalogImporter = catalogImporter;
        _filePicker = filePicker;
        _logger = logger;
        GamesView = CollectionViewSource.GetDefaultView(Games);
        GamesView.Filter = FilterGame;
        ScanCommand = new RelayCommand(
            async () => await ScanAsync(),
            () => !IsBusy && !IsImporting);
        ImportCatalogCommand = new RelayCommand(
            () => ImportTask = ImportCatalogAsync(),
            () => !IsImporting && !IsBusy);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<Game> Games { get; } = [];
    public ObservableCollection<CompatibilityEntryViewModel> CompatibilityEntries { get; } = [];
    public ICollectionView GamesView { get; }
    public RelayCommand ScanCommand { get; }
    public RelayCommand ImportCatalogCommand { get; }
    public Task ImportTask { get; private set; } = Task.CompletedTask;
    public Task CompatibilityLoadTask { get; private set; } = Task.CompletedTask;

    public Game? SelectedGame
    {
        get => _selectedGame;
        set
        {
            if (_isReplacingGames || !SetField(ref _selectedGame, value))
            {
                return;
            }

            NotifySelectedGameDetailsChanged();
            StartCompatibilityLoad(value);
        }
    }

    public string SelectedGameTitle => _selectedGame?.Name ?? "Игра не выбрана";

    public string SelectedGameAppIdText => _selectedGame is null
        ? "—"
        : _selectedGame.SteamAppId.ToString(CultureInfo.InvariantCulture);

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetField(ref _searchText, value))
            {
                GamesView.Refresh();
            }
        }
    }

    public string Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    public string ImportStatus
    {
        get => _importStatus;
        private set => SetField(ref _importStatus, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                NotifyCommandStatesChanged();
            }
        }
    }

    public bool IsImporting
    {
        get => _isImporting;
        private set
        {
            if (SetField(ref _isImporting, value))
            {
                NotifyCommandStatesChanged();
            }
        }
    }

    public bool IsCompatibilityLoading
    {
        get => _isCompatibilityLoading;
        private set => SetField(ref _isCompatibilityLoading, value);
    }

    public bool CompatibilityHasError
    {
        get => _compatibilityHasError;
        private set => SetField(ref _compatibilityHasError, value);
    }

    public bool IsCompatibilityEmpty
    {
        get => _isCompatibilityEmpty;
        private set => SetField(ref _isCompatibilityEmpty, value);
    }

    public string CompatibilityMessage
    {
        get => _compatibilityMessage;
        private set => SetField(ref _compatibilityMessage, value);
    }

    public async Task LoadAsync()
    {
        var games = await _repository.GetAllAsync();
        ReplaceGames(games.Where(game => game.IsInstalled));
        Status = $"В локальном каталоге: {Games.Count} игр.";
    }

    public async Task ImportCatalogAsync()
    {
        if (IsImporting || IsBusy)
        {
            return;
        }

        string? filePath;
        try
        {
            filePath = _filePicker.PickJsonFile();
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Compatibility catalog file selection failed");
            ImportStatus = "Не удалось выбрать файл каталога. Подробности записаны в журнал.";
            return;
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            ImportStatus = "Импорт не выполнялся: файл не выбран.";
            return;
        }

        IsImporting = true;
        ImportStatus = $"Импорт локального каталога из «{Path.GetFileName(filePath)}»…";
        try
        {
            var json = await File.ReadAllTextAsync(filePath);
            var result = await Task.Run(() => _catalogImporter.ImportAsync(json));
            if (!result.Succeeded)
            {
                var technicalDetails = string.Join(
                    Environment.NewLine,
                    result.Issues
                        .Where(issue => !string.IsNullOrWhiteSpace(issue.TechnicalDetails))
                        .Select(issue => issue.TechnicalDetails));
                if (!string.IsNullOrWhiteSpace(technicalDetails))
                {
                    _logger.Error(
                        "Compatibility catalog import from {FilePath} failed: {Issues}. Technical details: {TechnicalDetails}",
                        filePath,
                        string.Join("; ", result.Issues.Select(issue => $"{issue.Path}: {issue.Message}")),
                        technicalDetails);
                    ImportStatus = "Не удалось импортировать каталог. Подробности записаны в журнал.";
                    return;
                }

                _logger.Warning(
                    "Compatibility catalog import from {FilePath} was rejected: {Issues}",
                    filePath,
                    string.Join("; ", result.Issues.Select(issue => $"{issue.Path}: {issue.Message}")));
                ImportStatus = FormatImportFailure(result);
                return;
            }

            _logger.Information(
                "Compatibility catalog imported from {FilePath}: version {DatabaseVersion}, entries {EntryCount}",
                filePath,
                result.DatabaseVersion,
                result.EntryCount);

            if (_selectedGame is not null)
            {
                StartCompatibilityLoad(_selectedGame);
                await CompatibilityLoadTask;
                var catalogSummary =
                    $"Импорт завершён: версия каталога «{result.DatabaseVersion}», записей: {result.EntryCount}.";
                ImportStatus = CompatibilityHasError
                    ? $"{catalogSummary} Не удалось обновить сведения о выбранной игре; подробности записаны в журнал."
                    : $"{catalogSummary} Сведения о выбранной игре обновлены.";
            }
            else
            {
                ImportStatus =
                    $"Импорт завершён: версия каталога «{result.DatabaseVersion}», записей: {result.EntryCount}. Выберите игру, чтобы увидеть сведения.";
            }
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Compatibility catalog import failed for {FilePath}", filePath);
            ImportStatus = "Не удалось импортировать каталог. Подробности записаны в журнал.";
        }
        finally
        {
            IsImporting = false;
        }
    }

    private async Task ScanAsync()
    {
        IsBusy = true;
        Status = "Сканирование библиотек Steam…";
        _logger.Information("Steam scan started");
        try
        {
            var result = await _scanner.ScanAsync();
            await _repository.ApplyScanResultAsync(result);
            ReplaceGames((await _repository.GetAllAsync()).Where(game => game.IsInstalled));

            foreach (var issue in result.Issues)
            {
                _logger.Warning("Steam scan issue at {Location}: {Message}", issue.Location, issue.Message);
            }

            Status = result.Issues.Count == 0
                ? $"Найдено игр: {result.Games.Count}. Всего в каталоге: {Games.Count}."
                : $"Найдено игр: {result.Games.Count}; предупреждений: {result.Issues.Count}. {string.Join(" | ", result.Issues.Take(2).Select(issue => issue.Message))}";
            _logger.Information("Steam scan completed: {GameCount} games, {IssueCount} issues", result.Games.Count, result.Issues.Count);
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Steam scan or database update failed");
            Status = "Ошибка сканирования или сохранения. Подробности записаны в журнал.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void StartCompatibilityLoad(Game? game)
    {
        CancelCompatibilityLoad();
        var cts = new CancellationTokenSource();
        _compatibilityLoadCts = cts;
        var loadVersion = ++_compatibilityLoadVersion;

        if (game is null)
        {
            ReplaceCompatibilityEntries([]);
            IsCompatibilityLoading = false;
            CompatibilityHasError = false;
            IsCompatibilityEmpty = false;
            CompatibilityMessage = "Выберите игру в списке, чтобы посмотреть сведения о совместимости.";
            CompatibilityLoadTask = Task.CompletedTask;
            if (ReferenceEquals(_compatibilityLoadCts, cts))
            {
                _compatibilityLoadCts = null;
            }
            cts.Dispose();
            return;
        }

        ReplaceCompatibilityEntries([]);
        IsCompatibilityLoading = true;
        CompatibilityHasError = false;
        IsCompatibilityEmpty = false;
        CompatibilityMessage = $"Загрузка сведений о совместимости для «{game.Name}»…";
        CompatibilityLoadTask = LoadCompatibilityForSelectionAsync(game, cts, loadVersion);
    }

    private async Task LoadCompatibilityForSelectionAsync(
        Game game,
        CancellationTokenSource cts,
        long loadVersion)
    {
        try
        {
            // SQLite/EF Core may execute synchronous work before returning its first incomplete task.
            // Running the whole query on a worker keeps the WPF setter and UI thread responsive.
            var entries = await Task.Run(
                () => _compatibilityRepository.GetEntriesBySteamAppIdAsync(game.SteamAppId, cts.Token),
                cts.Token);
            if (loadVersion != _compatibilityLoadVersion)
            {
                return;
            }

            var items = entries
                .Select(entry => new CompatibilityEntryViewModel(entry))
                .ToArray();
            ReplaceCompatibilityEntries(items);
            IsCompatibilityLoading = false;
            if (items.Length == 0)
            {
                IsCompatibilityEmpty = true;
                CompatibilityMessage =
                    $"Для игры «{game.Name}» в локальном каталоге нет достоверных данных о совместимости.";
            }
            else
            {
                CompatibilityMessage = $"Известных решений: {items.Length}.";
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // A newer selection superseded this load; its state must not be overwritten.
        }
        catch (Exception exception)
        {
            if (loadVersion != _compatibilityLoadVersion)
            {
                _logger.Warning(
                    exception,
                    "Discarded stale compatibility catalog load failure for game {GameName} (Steam AppID {SteamAppId})",
                    game.Name,
                    game.SteamAppId);
                return;
            }

            _logger.Error(
                exception,
                "Compatibility catalog load failed for game {GameName} (Steam AppID {SteamAppId})",
                game.Name,
                game.SteamAppId);
            ReplaceCompatibilityEntries([]);
            IsCompatibilityLoading = false;
            CompatibilityHasError = true;
            IsCompatibilityEmpty = false;
            CompatibilityMessage =
                $"Не удалось загрузить сведения о совместимости для «{game.Name}». Подробности записаны в журнал.";
        }
        finally
        {
            Interlocked.CompareExchange(ref _compatibilityLoadCts, null, cts);
            cts.Dispose();
        }
    }

    private void CancelCompatibilityLoad()
    {
        try
        {
            _compatibilityLoadCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The previous load has already completed and disposed its token source.
        }
        catch (AggregateException exception)
        {
            _logger.Warning(exception, "Failed to cancel the previous compatibility catalog load");
        }
    }

    private void ReplaceCompatibilityEntries(IEnumerable<CompatibilityEntryViewModel> entries)
    {
        CompatibilityEntries.Clear();
        foreach (var entry in entries)
        {
            CompatibilityEntries.Add(entry);
        }
    }

    private void ReplaceGames(IEnumerable<Game> games)
    {
        var selectedAppId = _selectedGame?.SteamAppId;
        _isReplacingGames = true;
        try
        {
            Games.Clear();
            foreach (var game in games)
            {
                Games.Add(game);
            }
        }
        finally
        {
            _isReplacingGames = false;
        }

        if (selectedAppId is null)
        {
            return;
        }

        var restoredSelection = Games.FirstOrDefault(game => game.SteamAppId == selectedAppId.Value);
        ApplySelectionAfterGamesReplaced(restoredSelection);
    }

    private void ApplySelectionAfterGamesReplaced(Game? game)
    {
        _selectedGame = game;
        OnPropertyChanged(nameof(SelectedGame));
        NotifySelectedGameDetailsChanged();
        StartCompatibilityLoad(game);
    }

    private void NotifySelectedGameDetailsChanged()
    {
        OnPropertyChanged(nameof(SelectedGameTitle));
        OnPropertyChanged(nameof(SelectedGameAppIdText));
    }

    private void NotifyCommandStatesChanged()
    {
        ScanCommand.NotifyCanExecuteChanged();
        ImportCatalogCommand.NotifyCanExecuteChanged();
    }

    private static string FormatImportFailure(CompatibilityImportResult result)
    {
        if (result.Issues.Count == 0)
        {
            return "Импорт не выполнен: файл не прошёл проверку каталога.";
        }

        var firstIssue = result.Issues[0];
        var extraIssues = result.Issues.Count > 1
            ? $" (всего ошибок: {result.Issues.Count})"
            : string.Empty;
        return $"Импорт не выполнен: {firstIssue.Path} — {firstIssue.Message}{extraIssues}";
    }

    private bool FilterGame(object item)
    {
        if (item is not Game game || string.IsNullOrWhiteSpace(SearchText))
        {
            return item is Game;
        }

        return game.Name.Contains(SearchText, StringComparison.CurrentCultureIgnoreCase)
            || game.SteamAppId.ToString().Contains(SearchText, StringComparison.OrdinalIgnoreCase);
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

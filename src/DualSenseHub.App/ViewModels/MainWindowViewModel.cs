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
    private readonly IModSearchService _modSearchService;
    private readonly IExternalLinkLauncher _linkLauncher;
    private readonly ILogger _logger;
    private string _searchText = string.Empty;
    private string _searchKeywordsText = string.Empty;
    private string _status = "Готово к сканированию Steam.";
    private string _importStatus = "Импорт локального JSON-каталога ещё не выполнялся.";
    private string _searchStatus = "Выберите игру, чтобы искать модификации.";
    private bool _isBusy;
    private bool _isImporting;
    private bool _isSearching;
    private bool _searchHasError;
    private bool _isSearchPartial;
    private bool _isSearchEmpty;
    private Game? _selectedGame;
    private bool _isReplacingGames;
    private CancellationTokenSource? _compatibilityLoadCts;
    private long _compatibilityLoadVersion;
    private bool _isCompatibilityLoading;
    private bool _compatibilityHasError;
    private bool _isCompatibilityEmpty;
    private string _compatibilityMessage =
        "Выберите игру в списке, чтобы посмотреть сведения о совместимости.";
    private CancellationTokenSource? _searchCts;
    private long _searchVersion;

    public MainWindowViewModel(
        IGameScanner scanner,
        IGameRepository repository,
        ICompatibilityRepository compatibilityRepository,
        ICompatibilityCatalogImporter catalogImporter,
        ICompatibilityFilePicker filePicker,
        IModSearchService modSearchService,
        IExternalLinkLauncher linkLauncher,
        ILogger logger)
    {
        _scanner = scanner;
        _repository = repository;
        _compatibilityRepository = compatibilityRepository;
        _catalogImporter = catalogImporter;
        _filePicker = filePicker;
        _modSearchService = modSearchService;
        _linkLauncher = linkLauncher;
        _logger = logger;
        GamesView = CollectionViewSource.GetDefaultView(Games);
        GamesView.Filter = FilterGame;
        ScanCommand = new RelayCommand(
            async () => await ScanAsync(),
            () => !IsBusy && !IsImporting && !IsSearching);
        ImportCatalogCommand = new RelayCommand(
            () => ImportTask = ImportCatalogAsync(),
            () => !IsImporting && !IsBusy && !IsSearching);
        SearchCommand = new RelayCommand(StartSearch, () => CanSearch);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<Game> Games { get; } = [];
    public ObservableCollection<CompatibilityEntryViewModel> CompatibilityEntries { get; } = [];
    public ObservableCollection<ModSearchResultViewModel> SearchResults { get; } = [];
    public ObservableCollection<ModSearchSourceViewModel> SearchSources { get; } = [];
    public ICollectionView GamesView { get; }
    public RelayCommand ScanCommand { get; }
    public RelayCommand ImportCatalogCommand { get; }
    public RelayCommand SearchCommand { get; }
    public Task ImportTask { get; private set; } = Task.CompletedTask;
    public Task CompatibilityLoadTask { get; private set; } = Task.CompletedTask;
    public Task SearchTask { get; private set; } = Task.CompletedTask;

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
            ResetSearchForSelection(value is not null);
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

    public string SearchKeywordsText
    {
        get => _searchKeywordsText;
        set => SetField(ref _searchKeywordsText, value);
    }

    public string SearchStatus
    {
        get => _searchStatus;
        private set => SetField(ref _searchStatus, value);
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

    public bool IsSearching
    {
        get => _isSearching;
        private set
        {
            if (SetField(ref _isSearching, value))
            {
                NotifyCommandStatesChanged();
            }
        }
    }

    public bool SearchHasError
    {
        get => _searchHasError;
        private set => SetField(ref _searchHasError, value);
    }

    public bool IsSearchPartial
    {
        get => _isSearchPartial;
        private set => SetField(ref _isSearchPartial, value);
    }

    public bool IsSearchEmpty
    {
        get => _isSearchEmpty;
        private set => SetField(ref _isSearchEmpty, value);
    }

    public bool HasSearchResults => SearchResults.Count > 0;

    public bool CanSearch => _selectedGame is not null && !IsSearching && !IsBusy && !IsImporting;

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
            var fileSize = new FileInfo(filePath).Length;
            if (fileSize > CompatibilityCatalogContract.MaxImportDocumentBytes)
            {
                _logger.Warning(
                    "Compatibility catalog import from {FilePath} was rejected: file size {FileSize} bytes exceeds limit {LimitBytes} bytes",
                    filePath,
                    fileSize,
                    CompatibilityCatalogContract.MaxImportDocumentBytes);
                ImportStatus = FormatImportFailure(new CompatibilityImportResult(
                    false,
                    null,
                    0,
                    [
                        new CompatibilityValidationIssue(
                            "$",
                            $"Размер файла каталога превышает 16 МиБ ({CompatibilityCatalogContract.MaxImportDocumentBytes} байт).")
                    ]));
                return;
            }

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

            // A successful catalog import can remove or change local search results, so discard any
            // previously displayed search state for the current selection.
            ResetSearchForSelection(_selectedGame is not null);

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

    private void ResetSearchForSelection(bool hasSelection)
    {
        CancelSearch();
        _searchVersion++;
        ReplaceSearchResults([]);
        ReplaceSearchSources([]);
        IsSearching = false;
        SearchHasError = false;
        IsSearchPartial = false;
        IsSearchEmpty = false;
        SearchStatus = hasSelection
            ? "Нажмите «Найти модификации», чтобы искать решения для выбранной игры."
            : "Выберите игру, чтобы искать модификации.";
        SearchTask = Task.CompletedTask;
        NotifyCommandStatesChanged();
    }

    private void StartSearch()
    {
        if (!CanSearch)
        {
            return;
        }

        var game = _selectedGame!;
        if (!TryParseKeywords(_searchKeywordsText, out var keywords, out var keywordError))
        {
            ShowSearchValidationError(keywordError!);
            return;
        }

        ModSearchRequest request;
        try
        {
            request = new ModSearchRequest(game.Name, game.SteamAppId, keywords);
        }
        catch (ArgumentException exception)
        {
            _logger.Warning(
                exception,
                "Mod search request validation failed for game {GameName} (Steam AppID {SteamAppId})",
                game.Name,
                game.SteamAppId);
            ShowSearchValidationError(
                "Не удалось начать поиск: проверьте название игры и ключевые слова.");
            return;
        }

        CancelSearch();
        var version = ++_searchVersion;
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        ReplaceSearchResults([]);
        ReplaceSearchSources([]);
        SearchHasError = false;
        IsSearchPartial = false;
        IsSearchEmpty = false;
        IsSearching = true;
        SearchStatus = $"Поиск модификаций для «{game.Name}»…";
        _logger.Information(
            "Mod search started for {GameName} (Steam AppID {SteamAppId}) with {KeywordCount} keywords",
            game.Name,
            game.SteamAppId,
            request.Keywords.Count);
        SearchTask = RunSearchAsync(game, request, cts, version);
    }

    private void ShowSearchValidationError(string message)
    {
        CancelSearch();
        _searchVersion++;
        ReplaceSearchResults([]);
        ReplaceSearchSources([]);
        IsSearching = false;
        SearchHasError = true;
        IsSearchPartial = false;
        IsSearchEmpty = false;
        SearchStatus = message;
        NotifyCommandStatesChanged();
    }

    private async Task RunSearchAsync(
        Game game,
        ModSearchRequest request,
        CancellationTokenSource cts,
        long version)
    {
        try
        {
            // Keep all synchronous repository/provider work and asynchronous network waits off the UI thread.
            var response = await Task.Run(
                () => _modSearchService.SearchAsync(request, cts.Token),
                cts.Token);
            if (version != _searchVersion)
            {
                return;
            }

            if (response is null)
            {
                throw new InvalidOperationException("Mod search service returned no response.");
            }

            ApplySearchResponse(game, response);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // A newer selection or request superseded this search; its state must not be overwritten.
        }
        catch (Exception exception)
        {
            if (version != _searchVersion)
            {
                _logger.Warning(
                    exception,
                    "Discarded stale mod search failure for game {GameName} (Steam AppID {SteamAppId})",
                    game.Name,
                    game.SteamAppId);
                return;
            }

            _logger.Error(
                exception,
                "Mod search failed for game {GameName} (Steam AppID {SteamAppId})",
                game.Name,
                game.SteamAppId);
            ReplaceSearchResults([]);
            ReplaceSearchSources([]);
            SearchHasError = true;
            IsSearchPartial = false;
            IsSearchEmpty = false;
            SearchStatus = "Не удалось выполнить поиск модификаций. Подробности записаны в журнал.";
        }
        finally
        {
            Interlocked.CompareExchange(ref _searchCts, null, cts);
            cts.Dispose();
            if (version == _searchVersion)
            {
                IsSearching = false;
            }
        }
    }

    private void ApplySearchResponse(Game game, ModSearchResponse response)
    {
        var sourceNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in response.Sources)
        {
            if (!sourceNames.ContainsKey(source.SourceId))
            {
                sourceNames[source.SourceId] = source.DisplayName;
            }
        }

        var sourceItems = response.Sources
            .Select(source => new ModSearchSourceViewModel(source))
            .ToArray();
        var resultItems = response.Results
            .Select(result => new ModSearchResultViewModel(
                result,
                sourceNames.GetValueOrDefault(result.SourceId, result.SourceId),
                OpenResultPage))
            .ToArray();
        ReplaceSearchSources(sourceItems);
        ReplaceSearchResults(resultItems);

        var hasResults = resultItems.Length > 0;
        var hasUsableSource = response.Sources.Any(source =>
            source.Status is ModSearchSourceStatus.Succeeded or ModSearchSourceStatus.PartialSuccess);
        var hasSourceFailures = response.HasSourceFailures;
        SearchHasError = !hasUsableSource;
        IsSearchPartial = !SearchHasError && hasSourceFailures;
        IsSearchEmpty = !SearchHasError && !IsSearchPartial && !hasResults;
        if (SearchHasError)
        {
            SearchStatus =
                "Не удалось выполнить поиск: все источники завершились с ошибкой. Состояние каждого источника показано ниже.";
        }
        else if (IsSearchPartial)
        {
            SearchStatus = hasResults
                ? $"Поиск завершён частично: найдено результатов: {resultItems.Length}, но есть источники с предупреждениями или ошибками."
                : "Поиск завершён частично: подходящих результатов нет, но часть источников вернула предупреждения или ошибки.";
        }
        else if (IsSearchEmpty)
        {
            SearchStatus = "Поиск завершён: подходящих модификаций не найдено.";
        }
        else
        {
            SearchStatus = $"Поиск завершён: найдено результатов: {resultItems.Length}.";
        }

        _logger.Information(
            "Mod search completed for {GameName} (Steam AppID {SteamAppId}): {ResultCount} results, {SourceFailureCount} source warnings or failures",
            game.Name,
            game.SteamAppId,
            resultItems.Length,
            response.Sources.Count(source => source.Status != ModSearchSourceStatus.Succeeded));
        foreach (var source in response.Sources.Where(source =>
                     source.Status != ModSearchSourceStatus.Succeeded))
        {
            _logger.Warning(
                "Mod search source {SourceId} finished with {Status}: {Message}",
                source.SourceId,
                source.Status,
                source.Message);
        }
    }

    private void OpenResultPage(ModSearchResultViewModel result)
    {
        try
        {
            if (!_linkLauncher.TryOpen(result.SourceUrl))
            {
                _logger.Warning(
                    "Mod search source page URL was rejected by the external link launcher for {StableId} from {SourceId}",
                    result.StableId,
                    result.SourceId);
                SearchStatus =
                    "Не удалось открыть оригинальную страницу модификации. Подробности записаны в журнал.";
                return;
            }

            _logger.Information(
                "Opened mod search source page for {StableId} from {SourceId}",
                result.StableId,
                result.SourceId);
        }
        catch (Exception exception)
        {
            _logger.Error(
                exception,
                "Failed to open mod search source page for {StableId} from {SourceId}",
                result.StableId,
                result.SourceId);
            SearchStatus =
                "Не удалось открыть оригинальную страницу модификации. Подробности записаны в журнал.";
        }
    }

    private static bool TryParseKeywords(
        string? text,
        out IReadOnlyList<string> keywords,
        out string? errorMessage)
    {
        keywords = [];
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var parsed = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in text.Split([',', ';', '\r', '\n'], StringSplitOptions.None))
        {
            var keyword = part.Trim();
            if (keyword.Length == 0)
            {
                continue;
            }

            if (keyword.Any(char.IsControl))
            {
                errorMessage = "Ключевые слова не должны содержать управляющие символы.";
                return false;
            }

            if (keyword.Length > ModSearchRequest.MaxKeywordLength)
            {
                errorMessage =
                    $"Каждое ключевое слово должно быть не длиннее {ModSearchRequest.MaxKeywordLength} символов.";
                return false;
            }

            if (seen.Add(keyword))
            {
                parsed.Add(keyword);
            }
        }

        if (parsed.Count > ModSearchRequest.MaxKeywords)
        {
            errorMessage =
                $"Можно указать не более {ModSearchRequest.MaxKeywords} ключевых слов (через запятую).";
            return false;
        }

        keywords = parsed;
        return true;
    }

    private void CancelSearch()
    {
        var cts = Interlocked.Exchange(ref _searchCts, null);
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The previous search has already completed and disposed its token source.
        }
        catch (AggregateException exception)
        {
            _logger.Warning(exception, "Failed to cancel the previous mod search");
        }
    }

    private void ReplaceSearchResults(IEnumerable<ModSearchResultViewModel> results)
    {
        SearchResults.Clear();
        foreach (var result in results)
        {
            SearchResults.Add(result);
        }

        OnPropertyChanged(nameof(HasSearchResults));
    }

    private void ReplaceSearchSources(IEnumerable<ModSearchSourceViewModel> sources)
    {
        SearchSources.Clear();
        foreach (var source in sources)
        {
            SearchSources.Add(source);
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
        ResetSearchForSelection(game is not null);
    }

    private void NotifySelectedGameDetailsChanged()
    {
        OnPropertyChanged(nameof(SelectedGameTitle));
        OnPropertyChanged(nameof(SelectedGameAppIdText));
        OnPropertyChanged(nameof(CanSearch));
    }

    private void NotifyCommandStatesChanged()
    {
        ScanCommand.NotifyCanExecuteChanged();
        ImportCatalogCommand.NotifyCanExecuteChanged();
        SearchCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSearch));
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

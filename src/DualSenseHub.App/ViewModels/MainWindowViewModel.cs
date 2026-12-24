using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using Serilog;

namespace DualSenseHub.App.ViewModels;

public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private readonly IGameScanner _scanner;
    private readonly IGameRepository _repository;
    private readonly ILogger _logger;
    private string _searchText = string.Empty;
    private string _status = "Готово к сканированию Steam.";
    private bool _isBusy;

    public MainWindowViewModel(IGameScanner scanner, IGameRepository repository, ILogger logger)
    {
        _scanner = scanner;
        _repository = repository;
        _logger = logger;
        GamesView = CollectionViewSource.GetDefaultView(Games);
        GamesView.Filter = FilterGame;
        ScanCommand = new RelayCommand(async () => await ScanAsync(), () => !IsBusy);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<Game> Games { get; } = [];
    public ICollectionView GamesView { get; }
    public RelayCommand ScanCommand { get; }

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

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                ScanCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public async Task LoadAsync()
    {
        var games = await _repository.GetAllAsync();
        ReplaceGames(games.Where(game => game.IsInstalled));
        Status = $"В локальном каталоге: {Games.Count} игр.";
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
            Status = $"Ошибка сканирования или сохранения: {exception.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ReplaceGames(IEnumerable<Game> games)
    {
        Games.Clear();
        foreach (var game in games)
        {
            Games.Add(game);
        }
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
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }
}

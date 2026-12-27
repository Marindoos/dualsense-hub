using System.Globalization;
using System.Windows.Input;
using DualSenseHub.Core.Models;

namespace DualSenseHub.App.ViewModels;

public sealed class ModSearchResultViewModel
{
    public ModSearchResultViewModel(
        ModSearchResult result,
        string sourceDisplayName,
        Action<ModSearchResultViewModel> openSourcePage)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(openSourcePage);

        SourceId = result.SourceId;
        StableId = result.StableId;
        Title = result.Title;
        SourceName = string.IsNullOrWhiteSpace(sourceDisplayName) ? result.SourceId : sourceDisplayName;
        Description = result.Description;
        DescriptionText = string.IsNullOrWhiteSpace(result.Description)
            ? "Описание не указано."
            : result.Description;
        SourceUrl = result.SourceUrl;
        Author = result.Author;
        AuthorText = string.IsNullOrWhiteSpace(result.Author)
            ? "Автор: не указан"
            : $"Автор: {result.Author}";
        Version = result.Version;
        VersionText = string.IsNullOrWhiteSpace(result.Version)
            ? "Версия: не указана"
            : $"Версия: {result.Version}";
        UpdatedAt = result.UpdatedAt;
        UpdatedAtText = result.UpdatedAt is { } updatedAt
            ? $"Дата модификации: {updatedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
            : "Дата модификации: не указана";
        RepositoryActivityAt = result.RepositoryActivityAt;
        RepositoryActivityText = result.RepositoryActivityAt is { } activityAt
            ? $"Активность репозитория: {activityAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} (не дата модификации)"
            : null;
        Category = result.Category;
        CategoryText = result.Category is { } category
            ? $"Категория: {CompatibilityLabels.Format(category)}"
            : "Категория: не указана";
        var suppliedFeatures = result.Features;
        Features = suppliedFeatures.Count == 0
            ? []
            : Enum.GetValues<DualSenseFeature>()
                .Select(feature => new CompatibilityFeatureViewModel(
                    feature,
                    suppliedFeatures.FirstOrDefault(item => item.Feature == feature)?.Value))
                .ToArray();
        FeaturesText = Features.Count == 0 ? "Не указано." : string.Empty;
        Limitations = result.Limitations;
        LimitationsText = string.IsNullOrWhiteSpace(result.Limitations)
            ? "Ограничения: не указано"
            : $"Ограничения: {result.Limitations}";
        KnownConflicts = result.KnownConflicts;
        KnownConflictsText = string.IsNullOrWhiteSpace(result.KnownConflicts)
            ? "Известные конфликты: не указано"
            : $"Известные конфликты: {result.KnownConflicts}";
        MatchedTerms = result.MatchedTerms;
        MatchedTermsText = result.MatchedTerms.Count == 0
            ? null
            : $"Совпавшие термины: {string.Join(", ", result.MatchedTerms)}";
        RelevanceScore = result.RelevanceScore;
        TrustStatus = result.TrustStatus;
        TrustStatusLabel = CompatibilityLabels.Format(result.TrustStatus);
        TrustStatusLine = $"Проверка: {TrustStatusLabel}";
        TrustNote = result.TrustStatus == CompatibilityTrustStatus.Unverified
            ? "Совместимость не подтверждена: наличие результата не доказывает совместимость."
            : "Статус доверия взят из локального каталога; наличие результата не заменяет проверку.";
        OpenSourcePageCommand = new RelayCommand(() => openSourcePage(this));
    }

    public string StableId { get; }
    public string SourceId { get; }
    public string SourceName { get; }
    public string Title { get; }
    public string? Description { get; }
    public string DescriptionText { get; }
    public string SourceUrl { get; }
    public string? Author { get; }
    public string AuthorText { get; }
    public string? Version { get; }
    public string VersionText { get; }
    public DateTimeOffset? UpdatedAt { get; }
    public string UpdatedAtText { get; }
    public DateTimeOffset? RepositoryActivityAt { get; }
    public string? RepositoryActivityText { get; }
    public bool HasRepositoryActivity => RepositoryActivityAt is not null;
    public CompatibilityCategory? Category { get; }
    public string CategoryText { get; }
    public IReadOnlyList<CompatibilityFeatureViewModel> Features { get; }
    public bool HasFeatures => Features.Count > 0;
    public bool HasNoFeatures => Features.Count == 0;
    public string FeaturesText { get; }
    public string? Limitations { get; }
    public string LimitationsText { get; }
    public string? KnownConflicts { get; }
    public string KnownConflictsText { get; }
    public IReadOnlyList<string> MatchedTerms { get; }
    public string? MatchedTermsText { get; }
    public bool HasMatchedTerms => !string.IsNullOrWhiteSpace(MatchedTermsText);
    public double RelevanceScore { get; }
    public CompatibilityTrustStatus TrustStatus { get; }
    public string TrustStatusLabel { get; }
    public string TrustStatusLine { get; }
    public string TrustNote { get; }
    public bool IsUnverified => TrustStatus == CompatibilityTrustStatus.Unverified;
    public string SourceText => $"Источник: {SourceName}";
    public ICommand OpenSourcePageCommand { get; }
}

public sealed class ModSearchSourceViewModel
{
    public ModSearchSourceViewModel(ModSearchSourceState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        SourceId = state.SourceId;
        DisplayName = state.DisplayName;
        Status = state.Status;
        ResultCount = state.ResultCount;
        ResultCountText = $"Результатов: {state.ResultCount}";
        Message = state.Message;
        RetryAfterAt = state.RetryAfterAt;
        RetryAfterText = state.RetryAfterAt is { } retryAfter
            ? $"Ожидаемый сброс лимита: {retryAfter.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture)}"
            : null;
        StatusLabel = FormatStatus(state.Status);
        MessageText = string.IsNullOrWhiteSpace(state.Message)
            ? state.Status == ModSearchSourceStatus.Succeeded
                ? state.ResultCount == 0
                    ? "Подходящих результатов нет."
                    : "Источник завершил поиск без предупреждений."
                : state.Status == ModSearchSourceStatus.PartialSuccess
                    ? "Источник вернул только часть результатов."
                    : "Источник завершился с ошибкой."
            : state.Message;
    }

    public string SourceId { get; }
    public string DisplayName { get; }
    public ModSearchSourceStatus Status { get; }
    public string StatusLabel { get; }
    public int ResultCount { get; }
    public string ResultCountText { get; }
    public string? Message { get; }
    public string MessageText { get; }
    public DateTimeOffset? RetryAfterAt { get; }
    public string? RetryAfterText { get; }
    public bool HasRetryAfter => RetryAfterAt is not null;
    public bool IsSucceeded => Status == ModSearchSourceStatus.Succeeded;
    public bool IsPartialSuccess => Status == ModSearchSourceStatus.PartialSuccess;
    public bool HasError => Status is ModSearchSourceStatus.RateLimited
        or ModSearchSourceStatus.TimedOut
        or ModSearchSourceStatus.InvalidResponse
        or ModSearchSourceStatus.Failed;
    public string StatusLine => $"{DisplayName}: {StatusLabel}";

    private static string FormatStatus(ModSearchSourceStatus status) => status switch
    {
        ModSearchSourceStatus.Succeeded => "Успешно",
        ModSearchSourceStatus.PartialSuccess => "Частичный результат",
        ModSearchSourceStatus.RateLimited => "Лимит запросов",
        ModSearchSourceStatus.TimedOut => "Таймаут",
        ModSearchSourceStatus.InvalidResponse => "Некорректный ответ",
        ModSearchSourceStatus.Failed => "Ошибка",
        _ => status.ToString()
    };
}

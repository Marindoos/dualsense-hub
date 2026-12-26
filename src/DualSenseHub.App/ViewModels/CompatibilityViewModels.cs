using DualSenseHub.Core.Models;

namespace DualSenseHub.App.ViewModels;

public sealed class CompatibilityEntryViewModel
{
    public CompatibilityEntryViewModel(CompatibilityEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        SolutionKind = entry.SolutionKind;
        SolutionKindLabel = CompatibilityLabels.Format(entry.SolutionKind);
        Category = entry.Category;
        CategoryLabel = CompatibilityLabels.Format(entry.Category);
        SupportStatus = entry.SupportStatus;
        SupportStatusLabel = CompatibilityLabels.Format(entry.SupportStatus);
        TrustStatus = entry.TrustStatus;
        TrustStatusLabel = CompatibilityLabels.Format(entry.TrustStatus);
        Limitations = entry.Limitations;
        LimitationsText = string.IsNullOrWhiteSpace(entry.Limitations)
            ? "Не указаны"
            : entry.Limitations;
        Features = Enum.GetValues<DualSenseFeature>()
            .Select(feature => new CompatibilityFeatureViewModel(feature, entry.GetFeatureValue(feature)))
            .ToArray();
        Sources = entry.Sources
            .Select(source => new CompatibilitySourceViewModel(source))
            .ToArray();
        Mods = entry.Mods
            .Select(mod => new CompatibilityModViewModel(mod))
            .ToArray();
    }

    public CompatibilitySolutionKind SolutionKind { get; }
    public string SolutionKindLabel { get; }
    public CompatibilityCategory Category { get; }
    public string CategoryLabel { get; }
    public CompatibilitySupportStatus SupportStatus { get; }
    public string SupportStatusLabel { get; }
    public CompatibilityTrustStatus TrustStatus { get; }
    public string TrustStatusLabel { get; }
    public string? Limitations { get; }
    public string LimitationsText { get; }
    public IReadOnlyList<CompatibilityFeatureViewModel> Features { get; }
    public IReadOnlyList<CompatibilitySourceViewModel> Sources { get; }
    public IReadOnlyList<CompatibilityModViewModel> Mods { get; }

    public string CategoryLine => $"Категория: {CategoryLabel}";
    public string SupportStatusLine => $"Поддержка: {SupportStatusLabel}";
    public string TrustStatusLine => $"Проверка: {TrustStatusLabel}";
    public bool HasSources => Sources.Count > 0;
    public bool HasNoSources => Sources.Count == 0;
    public bool HasMods => Mods.Count > 0;
    public bool HasNoMods => Mods.Count == 0;
}

public sealed class CompatibilityFeatureViewModel
{
    public CompatibilityFeatureViewModel(DualSenseFeature feature, bool? value)
    {
        Feature = feature;
        FeatureLabel = CompatibilityLabels.Format(feature);
        Value = value;
        ValueLabel = value switch
        {
            true => "Поддерживается",
            false => "Не поддерживается",
            null => "Неизвестно"
        };
    }

    public DualSenseFeature Feature { get; }
    public string FeatureLabel { get; }
    public bool? Value { get; }
    public string ValueLabel { get; }
    public bool IsSupported => Value == true;
    public bool IsNotSupported => Value == false;
    public bool IsUnknown => Value is null;
    public string DisplayText => $"{FeatureLabel}: {ValueLabel}";
}

public sealed class CompatibilitySourceViewModel
{
    public CompatibilitySourceViewModel(SourceEvidence source)
    {
        ArgumentNullException.ThrowIfNull(source);

        Source = source.Source;
        Url = source.Url;
        Identifier = source.Identifier;
        RetrievedAt = source.RetrievedAt;
        Reference = !string.IsNullOrWhiteSpace(source.Url)
            ? source.Url
            : !string.IsNullOrWhiteSpace(source.Identifier)
                ? $"Идентификатор: {source.Identifier}"
                : "Ссылка не указана";
        RetrievedAtText = source.RetrievedAt is { } retrievedAt
            ? $"Получено: {retrievedAt:yyyy-MM-dd HH:mm zzz}"
            : null;
    }

    public string Source { get; }
    public string? Url { get; }
    public string? Identifier { get; }
    public DateTimeOffset? RetrievedAt { get; }
    public string Reference { get; }
    public string? RetrievedAtText { get; }
}

public sealed class CompatibilityModViewModel
{
    public CompatibilityModViewModel(Mod mod)
    {
        ArgumentNullException.ThrowIfNull(mod);

        Id = mod.Id;
        Name = mod.Name;
        Version = mod.Version;
        SourceUrl = mod.SourceUrl;
        SupportedGameVersions = mod.SupportedGameVersions;
        Limitations = mod.Limitations;
        KnownConflicts = mod.KnownConflicts;
        TrustStatus = mod.TrustStatus;
        TrustStatusLabel = CompatibilityLabels.Format(mod.TrustStatus);
        Features = Enum.GetValues<DualSenseFeature>()
            .Select(feature => new CompatibilityFeatureViewModel(feature, mod.GetFeatureValue(feature)))
            .ToArray();
    }

    public string Id { get; }
    public string Name { get; }
    public string Version { get; }
    public string SourceUrl { get; }
    public string? SupportedGameVersions { get; }
    public string? Limitations { get; }
    public string? KnownConflicts { get; }
    public CompatibilityTrustStatus TrustStatus { get; }
    public string TrustStatusLabel { get; }
    public IReadOnlyList<CompatibilityFeatureViewModel> Features { get; }

    public string VersionLine => $"Версия: {Version}";
    public string SourceUrlLine => $"Источник: {SourceUrl}";
    public string SupportedGameVersionsLine => $"Поддерживаемые версии игры: {SupportedGameVersionsText}";
    public string LimitationsLine => $"Ограничения: {LimitationsText}";
    public string KnownConflictsLine => $"Известные конфликты: {KnownConflictsText}";
    public string TrustStatusLine => $"Проверка: {TrustStatusLabel}";
    public string SupportedGameVersionsText => string.IsNullOrWhiteSpace(SupportedGameVersions)
        ? "Не указаны"
        : SupportedGameVersions;
    public string LimitationsText => string.IsNullOrWhiteSpace(Limitations)
        ? "Не указаны"
        : Limitations;
    public string KnownConflictsText => string.IsNullOrWhiteSpace(KnownConflicts)
        ? "Не указаны"
        : KnownConflicts;
}

internal static class CompatibilityLabels
{
    public static string Format(CompatibilitySolutionKind kind) => kind switch
    {
        CompatibilitySolutionKind.Native => "Нативная поддержка",
        CompatibilitySolutionKind.Modification => "Модификация",
        CompatibilitySolutionKind.Emulation => "Эмуляция",
        _ => kind.ToString()
    };

    public static string Format(CompatibilityCategory category) => category switch
    {
        CompatibilityCategory.Native => "Нативная поддержка",
        CompatibilityCategory.NativeMod => "Полноценная модификация",
        CompatibilityCategory.IconMod => "Замена иконок",
        CompatibilityCategory.AdaptiveTriggers => "Адаптивные триггеры",
        CompatibilityCategory.HapticFeedback => "Тактильная отдача",
        CompatibilityCategory.ControllerSpeaker => "Динамик контроллера",
        CompatibilityCategory.Gyroscope => "Гироскоп",
        CompatibilityCategory.SteamInput => "Steam Input",
        CompatibilityCategory.Ds4Windows => "DS4Windows",
        _ => category.ToString()
    };

    public static string Format(CompatibilitySupportStatus status) => status switch
    {
        CompatibilitySupportStatus.FullySupported => "Полностью поддерживается",
        CompatibilitySupportStatus.PartiallySupported => "Частично поддерживается",
        CompatibilitySupportStatus.NotSupported => "Не поддерживается",
        CompatibilitySupportStatus.Unknown => "Нет достоверной информации",
        _ => status.ToString()
    };

    public static string Format(CompatibilityTrustStatus status) => status switch
    {
        CompatibilityTrustStatus.Verified => "Verified — проверено",
        CompatibilityTrustStatus.Known => "Known — известно",
        CompatibilityTrustStatus.Unverified => "Unverified — не проверено",
        _ => status.ToString()
    };

    public static string Format(DualSenseFeature feature) => feature switch
    {
        DualSenseFeature.PlayStationIcons => "Иконки PlayStation",
        DualSenseFeature.AdaptiveTriggers => "Адаптивные триггеры",
        DualSenseFeature.HapticFeedback => "Тактильная отдача",
        DualSenseFeature.ControllerSpeaker => "Динамик контроллера",
        DualSenseFeature.Gyroscope => "Гироскоп",
        _ => feature.ToString()
    };
}

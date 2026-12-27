namespace DualSenseHub.Core.Models;

/// <summary>
/// Well-known source identifiers used by the search pipeline.
/// The local compatibility catalog is always searched, even when all network providers fail.
/// </summary>
public static class ModSearchSourceIds
{
    public const string LocalCatalog = "local-catalog";
}

/// <summary>
/// Final state of a search source for one query. Empty successful responses are <see cref="Succeeded"/>.
/// <see cref="PartialSuccess"/> means the source completed enough work to return usable candidates,
/// but at least one internal operation failed; <see cref="ModSearchSourceState.Message"/> carries a
/// user-safe warning and <see cref="ModSearchSourceState.RetryAfterAt"/> can still be present.
/// </summary>
public enum ModSearchSourceStatus
{
    Succeeded,
    RateLimited,
    TimedOut,
    InvalidResponse,
    Failed,
    PartialSuccess
}

/// <summary>
/// Validated search request. At least one of <see cref="SteamAppId"/> or <see cref="GameName"/> is required.
/// <see cref="Keywords"/> are optional extra terms (for example, feature names) added to the canonical
/// DualSense search terms and ranking vocabulary.
/// </summary>
public sealed record ModSearchRequest
{
    public const int MaxGameNameLength = 120;
    public const int MaxKeywordLength = 48;
    public const int MaxKeywords = 8;
    public const int MaxResultsPerSourceLimit = 100;
    public const int DefaultMaxResultsPerSource = 30;

    public ModSearchRequest(
        string? gameName,
        int? steamAppId,
        IReadOnlyList<string>? keywords = null,
        int maxResultsPerSource = DefaultMaxResultsPerSource)
    {
        if (steamAppId is null && string.IsNullOrWhiteSpace(gameName))
        {
            throw new ArgumentException("Укажите Steam AppID или название игры для поиска.");
        }

        if (steamAppId is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(steamAppId),
                "Steam AppID должен быть положительным целым числом.");
        }

        if (maxResultsPerSource is < 1 or > MaxResultsPerSourceLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxResultsPerSource),
                $"Количество результатов на источник должно быть от 1 до {MaxResultsPerSourceLimit}.");
        }

        var normalizedName = NormalizeGameName(gameName);
        if (normalizedName is not null && normalizedName.Length > MaxGameNameLength)
        {
            throw new ArgumentException(
                $"Название игры не должно превышать {MaxGameNameLength} символов.",
                nameof(gameName));
        }

        var normalizedKeywords = new List<string>();
        if (keywords is not null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var keyword in keywords)
            {
                if (keyword is null)
                {
                    continue;
                }

                var trimmed = keyword.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                if (trimmed.Length > MaxKeywordLength)
                {
                    throw new ArgumentException(
                        $"Ключевое слово не должно превышать {MaxKeywordLength} символов.",
                        nameof(keywords));
                }

                if (trimmed.Any(char.IsControl))
                {
                    throw new ArgumentException(
                        "Ключевое слово не должно содержать управляющие символы.",
                        nameof(keywords));
                }

                if (seen.Add(trimmed))
                {
                    normalizedKeywords.Add(trimmed);
                }
            }
        }

        if (normalizedKeywords.Count > MaxKeywords)
        {
            throw new ArgumentException(
                $"Можно передать не более {MaxKeywords} дополнительных ключевых слов.",
                nameof(keywords));
        }

        GameName = normalizedName;
        SteamAppId = steamAppId;
        Keywords = normalizedKeywords;
        MaxResultsPerSource = maxResultsPerSource;
    }

    public string? GameName { get; }
    public int? SteamAppId { get; }
    public IReadOnlyList<string> Keywords { get; }
    public int MaxResultsPerSource { get; }

    private static string? NormalizeGameName(string? gameName)
    {
        if (string.IsNullOrWhiteSpace(gameName))
        {
            return null;
        }

        var trimmed = gameName.Trim();
        if (trimmed.Any(char.IsControl))
        {
            throw new ArgumentException("Название игры не должно содержать управляющие символы.", nameof(gameName));
        }

        if (!trimmed.Any(character => !char.IsWhiteSpace(character) && character != '"'))
        {
            throw new ArgumentException("Название игры должно содержать значимые символы.", nameof(gameName));
        }

        return trimmed;
    }
}

/// <summary>
/// One reported DualSense feature state for a mod candidate or result.
/// <see cref="Value"/> is <c>true</c> when supported, <c>false</c> when explicitly unsupported,
/// and <c>null</c> when unknown. An absent feature entry is unknown, never <c>false</c>.
/// </summary>
public sealed record ModSearchFeature(DualSenseFeature Feature, bool? Value);

/// <summary>
/// Normalized provider candidate before relevance scoring. Providers must preserve the original page URL.
/// A missing category/version/author/date means unknown, not "not supported".
/// <see cref="UpdatedAt"/> is a mod date when the source actually provides one;
/// <see cref="RepositoryActivityAt"/> is repository-level activity (for example GitHub <c>pushed_at</c> or
/// <c>updated_at</c>) and must not be presented as the mod release date.
/// <see cref="Features"/>, <see cref="Limitations"/> and <see cref="KnownConflicts"/> are catalog metadata:
/// empty/null means the source did not provide the information, not absence of support or conflicts.
/// <see cref="Tags"/> are searchable provider metadata only and never proof of compatibility.
/// </summary>
public sealed record ModSearchCandidate
{
    public required string StableId { get; init; }
    public required string Title { get; init; }
    public string? Description { get; init; }
    public required string SourceUrl { get; init; }
    public string? DownloadUrl { get; init; }
    public string? Author { get; init; }
    public string? Version { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }
    public DateTimeOffset? RepositoryActivityAt { get; init; }
    public CompatibilityCategory? Category { get; init; }
    public IReadOnlyList<ModSearchFeature> Features { get; init; } = [];
    public string? Limitations { get; init; }
    public string? KnownConflicts { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
}

/// <summary>
/// Result returned by one provider. <see cref="ModSearchSourceStatus.PartialSuccess"/> carries usable
/// candidates plus a user-safe warning about the failed internal operation; other non-success statuses
/// carry a user-safe message and no usable candidates.
/// </summary>
public sealed record ModSearchProviderResult(
    IReadOnlyList<ModSearchCandidate> Candidates,
    ModSearchSourceStatus Status = ModSearchSourceStatus.Succeeded,
    string? Message = null,
    DateTimeOffset? RetryAfterAt = null);

/// <summary>
/// State of one source after aggregation. <see cref="ResultCount"/> is the number of final results
/// contributed by the source after filtering, deduplication and the per-source limit.
/// </summary>
public sealed record ModSearchSourceState(
    string SourceId,
    string DisplayName,
    ModSearchSourceStatus Status,
    int ResultCount,
    string? Message = null,
    DateTimeOffset? RetryAfterAt = null);

/// <summary>
/// Normalized, filtered and ranked search finding.
/// Local catalog entries keep their catalog <see cref="TrustStatus"/>; external provider findings are always
/// <see cref="CompatibilityTrustStatus.Unverified"/>. Relevance scoring, provider metadata and keyword matches
/// never promote trust automatically.
/// <see cref="Features"/>, <see cref="Limitations"/> and <see cref="KnownConflicts"/> are populated from the
/// local catalog when available; external providers leave them empty/null when they do not provide them.
/// </summary>
public sealed record ModSearchResult
{
    public required string StableId { get; init; }
    public required string SourceId { get; init; }
    public required string Title { get; init; }
    public string? Description { get; init; }
    public required string SourceUrl { get; init; }
    public string? DownloadUrl { get; init; }
    public string? Author { get; init; }
    public string? Version { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }

    /// <summary>
    /// Repository-level activity date supplied by an external source (for example GitHub <c>pushed_at</c>).
    /// It is not a mod release date and is kept separate from <see cref="UpdatedAt"/>.
    /// </summary>
    public DateTimeOffset? RepositoryActivityAt { get; init; }

    public CompatibilityCategory? Category { get; init; }
    public IReadOnlyList<ModSearchFeature> Features { get; init; } = [];
    public string? Limitations { get; init; }
    public string? KnownConflicts { get; init; }
    public IReadOnlyList<string> MatchedTerms { get; init; } = [];
    public double RelevanceScore { get; init; }
    public CompatibilityTrustStatus TrustStatus { get; init; } = CompatibilityTrustStatus.Unverified;
}

/// <summary>
/// Combined results of the local catalog and all configured providers.
/// A failed or partially successful source is reported in <see cref="Sources"/> and never discards
/// results from other sources. <see cref="HasSourceFailures"/> is true for any source that is not
/// <see cref="ModSearchSourceStatus.Succeeded"/>, including <see cref="ModSearchSourceStatus.PartialSuccess"/>.
/// </summary>
public sealed record ModSearchResponse(
    IReadOnlyList<ModSearchResult> Results,
    IReadOnlyList<ModSearchSourceState> Sources)
{
    public bool HasSourceFailures => Sources.Any(source => source.Status != ModSearchSourceStatus.Succeeded);
}

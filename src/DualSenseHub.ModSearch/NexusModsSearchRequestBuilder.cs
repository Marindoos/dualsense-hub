using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DualSenseHub.ModSearch;

/// <summary>
/// Builds official Nexus Mods API request bodies. The v3 mod search endpoint accepts one
/// query string whose space-separated words must all appear in mod names and does not support
/// OR or description search; the provider therefore runs a bounded set of separate searches.
/// Game lookup normalizes neutral trademark marks and apostrophes before calling GraphQL.
/// </summary>
internal static class NexusModsSearchRequestBuilder
{
    public const string ExcludedAdultFilter = "exclude";
    public const string PageType = "page";
    public const int GameLookupCount = 50;
    public const int MaxSearchQueries = 17;
    public const int MinSearchQuerySignificantCharacters = 2;
    public const int MaxSearchQueryLength = 100;

    /// <summary>
    /// Bounded base queries covering the canonical DualSense vocabulary from SPEC §4.5
    /// (including PS5/PS4/PlayStation console terms). The v3 API requires every query word to be
    /// present in the mod name, so each query is intentionally short and independent. The
    /// "dual sense" form covers both DualSense and Dual Sense at the live API, so a separate
    /// "dualsense" query is unnecessary.
    /// </summary>
    public static readonly IReadOnlyList<string> BaseSearchQueries =
    [
        "dual sense",
        "ps5",
        "ps4",
        "playstation",
        "ps icons",
        "adaptive trigger",
        "haptic",
        "controller speaker",
        "gyro"
    ];

    public static readonly string GameLookupQuery =
        "query NexusGameLookup($name: String!) { games(filter: { name: [{ value: $name, op: WILDCARD }] }, sort: [{ name: { direction: ASC } }], count: "
        + GameLookupCount.ToString(CultureInfo.InvariantCulture)
        + ") { nodes { name domainName } } }";

    private static readonly HashSet<char> RemovedNeutralMarks =
    [
        '\u00AE', // ®
        '\u2122', // ™
        '\u00A9', // ©
        '\u2120'  // ℠
    ];

    private static readonly HashSet<char> ApostropheVariants =
    [
        '\u2019', // ’
        '\u2018', // ‘
        '\u201B', // ‛
        '\u02BC', // ʼ
        '\u2032', // ′
        '\uFF07'  // ＇
    ];

    /// <summary>
    /// Removes neutral marks (®, ™, ©, ℠), normalizes apostrophe variants to ASCII <c>'</c>,
    /// trims and collapses whitespace. Other punctuation is preserved because Nexus game lookup
    /// matches punctuation.
    /// </summary>
    public static string NormalizeGameNameForLookup(string? gameName)
    {
        if (string.IsNullOrWhiteSpace(gameName))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(gameName.Length);
        var pendingSpace = false;
        foreach (var character in gameName)
        {
            if (RemovedNeutralMarks.Contains(character))
            {
                continue;
            }

            var normalizedCharacter = ApostropheVariants.Contains(character) ? '\'' : character;
            if (char.IsWhiteSpace(normalizedCharacter))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(normalizedCharacter);
        }

        return builder.ToString();
    }

    public static bool IsUsableGameLookupName(string? normalizedGameName)
    {
        if (string.IsNullOrWhiteSpace(normalizedGameName))
        {
            return false;
        }

        var significantCharacters = 0;
        foreach (var character in normalizedGameName)
        {
            if (!char.IsWhiteSpace(character))
            {
                significantCharacters++;
            }
        }

        return significantCharacters >= MinSearchQuerySignificantCharacters;
    }

    public static string NormalizeSearchQuery(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var tokens = ModSearchText.Tokenize(value);
        if (tokens.Length == 0)
        {
            return string.Empty;
        }

        var normalized = string.Join(" ", tokens);
        var significantCharacters = normalized.Length - (tokens.Length - 1);
        return significantCharacters < MinSearchQuerySignificantCharacters
            || normalized.Length > MaxSearchQueryLength
            ? string.Empty
            : normalized;
    }

    public static IReadOnlyList<string> BuildSearchQueries(IReadOnlyList<string>? keywords)
    {
        var queries = new List<string>(MaxSearchQueries);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var baseQuery in BaseSearchQueries)
        {
            AddQuery(queries, seen, baseQuery);
        }

        if (keywords is not null)
        {
            foreach (var keyword in keywords)
            {
                if (queries.Count >= MaxSearchQueries)
                {
                    break;
                }

                AddQuery(queries, seen, keyword);
            }
        }

        return queries;
    }

    public static string BuildGameLookupBody(string? gameName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameName);
        var normalizedGameName = NormalizeGameNameForLookup(gameName);
        if (!IsUsableGameLookupName(normalizedGameName))
        {
            throw new ArgumentException(
                "Название игры для определения домена Nexus Mods должно содержать не менее двух значимых символов.",
                nameof(gameName));
        }

        return JsonSerializer.Serialize(new
        {
            query = GameLookupQuery,
            variables = new { name = normalizedGameName }
        });
    }

    public static string BuildSearchBody(
        string query,
        int pageSize,
        IReadOnlyList<string>? gameDomains)
    {
        var normalizedQuery = NormalizeSearchQuery(query);
        if (normalizedQuery.Length == 0)
        {
            throw new ArgumentException(
                $"Поисковый запрос Nexus Mods должен содержать не менее {MinSearchQuerySignificantCharacters} значимых символов и быть не длиннее {MaxSearchQueryLength} символов.",
                nameof(query));
        }

        if (pageSize is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "Размер страницы Nexus Mods должен быть от 1 до 100.");
        }

        if (gameDomains is not { Count: 1 }
            || !ModSearchUrl.TryValidateNexusGameDomain(gameDomains[0], out var gameDomain))
        {
            throw new ArgumentException(
                "Для поиска Nexus Mods требуется ровно один подтверждённый домен игры.",
                nameof(gameDomains));
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("query", normalizedQuery);
            writer.WriteStartObject("filters");
            writer.WriteString("adult", ExcludedAdultFilter);
            writer.WriteStartArray("games");
            writer.WriteStringValue(gameDomain);
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteStartObject("pagination");
            writer.WriteString("type", PageType);
            writer.WriteNumber("page", 1);
            writer.WriteNumber("page_size", pageSize);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void AddQuery(List<string> queries, HashSet<string> seen, string? value)
    {
        if (queries.Count >= MaxSearchQueries)
        {
            return;
        }

        var normalized = NormalizeSearchQuery(value);
        if (normalized.Length > 0 && seen.Add(normalized))
        {
            queries.Add(normalized);
        }
    }
}

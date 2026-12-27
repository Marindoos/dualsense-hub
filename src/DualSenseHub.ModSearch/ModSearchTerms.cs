namespace DualSenseHub.ModSearch;

internal sealed record SearchTermDefinition(
    string Label,
    double Weight,
    IReadOnlyList<string[]> AliasTokens);

internal sealed record AdditionalSearchTerm(
    string Label,
    double Weight,
    string[] Tokens);

internal static class ModSearchTerms
{
    public const string PrimaryLabel = "dualsense";
    private const double AdditionalKeywordWeight = 6;

    public static readonly IReadOnlyList<SearchTermDefinition> Canonical =
    [
        CreateTerm("dualsense", 20, "dualsense", "dual sense", "dualsensex", "dualsensemod"),
        CreateTerm("adaptive triggers", 10, "adaptive triggers", "adaptive trigger"),
        CreateTerm("haptic feedback", 10, "haptic feedback", "haptic", "haptics"),
        CreateTerm("playstation icons", 10, "playstation icons", "playstation icon", "ps icons", "ps icon", "ps4 icons", "ps4 icon", "ps5 icons", "ps5 icon", "ps4 button icons", "ps4 button icon", "ps5 button icons", "ps5 button icon", "ps button icons", "ps button icon", "playstation button icons", "playstation button icon", "playstation prompts", "playstation prompt", "ps4 prompts", "ps4 prompt", "ps5 prompts", "ps5 prompt", "ps prompts", "ps prompt", "playstation button prompts", "playstation button prompt", "ps button prompts", "ps button prompt"),
        CreateTerm("controller speaker", 10, "controller speaker", "controller speakers"),
        CreateTerm("gyroscope", 10, "gyroscope", "gyro")
    ];

    public static readonly IReadOnlyList<string> DefaultQueryLabels =
    [
        "adaptive triggers",
        "haptic feedback",
        "playstation icons",
        "controller speaker",
        "gyroscope"
    ];

    private static readonly HashSet<string> CanonicalAliasPhrases = BuildCanonicalAliasPhrases();

    public static IReadOnlyList<AdditionalSearchTerm> GetAdditionalTerms(IReadOnlyList<string> keywords)
    {
        var result = new List<AdditionalSearchTerm>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var keyword in keywords)
        {
            var trimmed = keyword.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var tokens = ModSearchText.Tokenize(trimmed);
            if (tokens.Length == 0)
            {
                continue;
            }

            var normalizedPhrase = string.Join(" ", tokens);
            if (CanonicalAliasPhrases.Contains(normalizedPhrase) || !seen.Add(normalizedPhrase))
            {
                continue;
            }

            result.Add(new AdditionalSearchTerm(trimmed, AdditionalKeywordWeight, tokens));
        }

        return result;
    }

    public static IReadOnlyList<string> GetQueryTerms(IReadOnlyList<string> keywords)
    {
        var terms = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddTerm(terms, seen, PrimaryLabel);
        foreach (var keyword in keywords)
        {
            AddTerm(terms, seen, keyword);
        }

        foreach (var label in DefaultQueryLabels)
        {
            AddTerm(terms, seen, label);
        }

        return terms;
    }

    private static void AddTerm(List<string> terms, HashSet<string> seen, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var tokens = ModSearchText.Tokenize(value);
        if (tokens.Length == 0)
        {
            return;
        }

        var normalized = string.Join(" ", tokens);
        if (seen.Add(normalized))
        {
            terms.Add(normalized);
        }
    }

    private static SearchTermDefinition CreateTerm(string label, double weight, params string[] aliases)
    {
        var aliasTokens = aliases
            .Select(alias => ModSearchText.Tokenize(alias))
            .Where(tokens => tokens.Length > 0)
            .ToArray();
        return new SearchTermDefinition(label, weight, aliasTokens);
    }

    private static HashSet<string> BuildCanonicalAliasPhrases()
    {
        var phrases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var term in Canonical)
        {
            phrases.Add(string.Join(" ", ModSearchText.Tokenize(term.Label)));
            foreach (var alias in term.AliasTokens)
            {
                phrases.Add(string.Join(" ", alias));
            }
        }

        return phrases;
    }
}

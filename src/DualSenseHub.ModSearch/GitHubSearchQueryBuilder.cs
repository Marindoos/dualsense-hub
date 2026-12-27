using System.Globalization;
using System.Text;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModSearch;

/// <summary>
/// Builds an official GitHub repository search query scoped to name, description and topics.
/// GitHub search accepts at most 5 AND/OR/NOT operators and 256 query characters (excluding qualifiers),
/// so identity and term groups are capped conservatively below those limits.
/// </summary>
internal static class GitHubSearchQueryBuilder
{
    private const int MaxQueryLength = 256;
    private const int MaxOrOperators = 5;

    // Only fields present in the REST response are searched: name, description and topics.
    // README contents are not returned by the API and searching them would produce matches
    // that cannot be verified without HTML scraping or extra README requests.
    private const string ScopeQualifier = "in:name,description,topics";

    public static string Build(ModSearchRequest request)
    {
        var identityParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(request.GameName))
        {
            var sanitizedGameName = SanitizePhrase(request.GameName);
            if (sanitizedGameName.Length > 0)
            {
                identityParts.Add(Quote(sanitizedGameName));
            }
        }

        if (request.SteamAppId is int steamAppId)
        {
            identityParts.Add(steamAppId.ToString(CultureInfo.InvariantCulture));
        }

        if (identityParts.Count == 0)
        {
            throw new InvalidOperationException("Запрос не содержит условий поиска GitHub.");
        }

        var identityClause = identityParts.Count == 1
            ? identityParts[0]
            : $"({string.Join(" OR ", identityParts)})";
        var identityOrCount = identityParts.Count - 1;
        var maxTerms = MaxOrOperators - identityOrCount + 1;

        var termPool = ModSearchTerms.GetQueryTerms(request.Keywords)
            .Select(SanitizePhrase)
            .Where(term => term.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var chosenTerms = new List<string>();
        foreach (var term in termPool)
        {
            if (chosenTerms.Count >= maxTerms)
            {
                break;
            }

            chosenTerms.Add(term);
        }

        while (chosenTerms.Count > 1
               && BuildQueryText(identityClause, chosenTerms).Length > MaxQueryLength)
        {
            chosenTerms.RemoveAt(chosenTerms.Count - 1);
        }

        return $"{BuildQueryText(identityClause, chosenTerms)} {ScopeQualifier}";
    }

    private static string BuildQueryText(string identityClause, IReadOnlyList<string> terms)
    {
        var quotedTerms = terms.Select(Quote).ToArray();
        var termsClause = quotedTerms.Length == 1
            ? quotedTerms[0]
            : $"({string.Join(" OR ", quotedTerms)})";
        return $"{identityClause} {termsClause}";
    }

    private static string Quote(string value) => $"\"{value}\"";

    private static string SanitizePhrase(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;
        foreach (var character in value)
        {
            if (char.IsControl(character) || character == '"' || character == '\\' || char.IsWhiteSpace(character))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace && builder.Length > 0)
            {
                builder.Append(' ');
            }

            pendingSpace = false;
            builder.Append(character);
        }

        return builder.ToString().Trim();
    }
}

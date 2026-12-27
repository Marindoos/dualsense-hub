using System.Text.Json;

namespace DualSenseHub.ModSearch;

internal enum NexusGameLookupMatch
{
    NotFound,
    Matched,
    Ambiguous
}

/// <summary>
/// Result of parsing the official GraphQL game lookup used to resolve a single Nexus Mods game domain.
/// Exact normalized token equality is required; sequels and other partial matches are rejected.
/// </summary>
internal sealed record NexusModsGameLookupParseResult(
    bool IsValid,
    NexusGameLookupMatch Match,
    string? Domain,
    string? ErrorMessage)
{
    public static NexusModsGameLookupParseResult Invalid(string errorMessage)
    {
        return new NexusModsGameLookupParseResult(false, NexusGameLookupMatch.NotFound, null, errorMessage);
    }

    public static NexusModsGameLookupParseResult NotFound()
    {
        return new NexusModsGameLookupParseResult(true, NexusGameLookupMatch.NotFound, null, null);
    }

    public static NexusModsGameLookupParseResult Matched(string domain)
    {
        return new NexusModsGameLookupParseResult(true, NexusGameLookupMatch.Matched, domain, null);
    }

    public static NexusModsGameLookupParseResult Ambiguous()
    {
        return new NexusModsGameLookupParseResult(true, NexusGameLookupMatch.Ambiguous, null, null);
    }
}

internal static class NexusModsGameLookupResponseParser
{
    private const int MaxGameNameLength = 256;

    public static NexusModsGameLookupParseResult Parse(string json, string? requestedGameName)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return NexusModsGameLookupParseResult.Invalid("Nexus Mods вернул пустой ответ при определении игры.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return NexusModsGameLookupParseResult.Invalid("Nexus Mods вернул некорректный JSON при определении игры.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return NexusModsGameLookupParseResult.Invalid(
                    "Nexus Mods вернул ответ при определении игры неожиданного формата.");
            }

            if (root.TryGetProperty("errors", out var errorsElement))
            {
                if (errorsElement.ValueKind != JsonValueKind.Array
                    || errorsElement.GetArrayLength() > 0)
                {
                    return NexusModsGameLookupParseResult.Invalid(
                        "Nexus Mods вернул ошибку при определении игры.");
                }
            }

            if (!root.TryGetProperty("data", out var dataElement)
                || dataElement.ValueKind != JsonValueKind.Object
                || !dataElement.TryGetProperty("games", out var gamesElement)
                || gamesElement.ValueKind != JsonValueKind.Object
                || !gamesElement.TryGetProperty("nodes", out var nodesElement)
                || nodesElement.ValueKind != JsonValueKind.Array)
            {
                return NexusModsGameLookupParseResult.Invalid(
                    "Nexus Mods вернул ответ при определении игры без списка игр.");
            }

            var games = new List<(string Name, string Domain)>();
            foreach (var node in nodesElement.EnumerateArray())
            {
                if (TryParseGame(node, out var name, out var domain))
                {
                    games.Add((name, domain));
                }
            }

            return SelectGame(games, requestedGameName);
        }
    }

    private static bool TryParseGame(JsonElement node, out string name, out string domain)
    {
        name = string.Empty;
        domain = string.Empty;
        if (node.ValueKind != JsonValueKind.Object
            || !node.TryGetProperty("name", out var nameElement)
            || nameElement.ValueKind != JsonValueKind.String
            || !node.TryGetProperty("domainName", out var domainElement)
            || domainElement.ValueKind != JsonValueKind.String
            || !ModSearchUrl.TryValidateNexusGameDomain(domainElement.GetString(), out var validatedDomain))
        {
            return false;
        }

        var rawName = nameElement.GetString();
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return false;
        }

        var trimmedName = rawName.Trim();
        if (trimmedName.Length > MaxGameNameLength || trimmedName.Any(char.IsControl))
        {
            return false;
        }

        name = trimmedName;
        domain = validatedDomain;
        return true;
    }

    private static NexusModsGameLookupParseResult SelectGame(
        IReadOnlyList<(string Name, string Domain)> games,
        string? requestedGameName)
    {
        if (games.Count == 0)
        {
            return NexusModsGameLookupParseResult.NotFound();
        }

        var normalizedRequestedName = NexusModsSearchRequestBuilder.NormalizeGameNameForLookup(requestedGameName);
        var namePhrases = ModSearchText.GetGameNamePhrases(normalizedRequestedName);
        if (namePhrases.Length == 0)
        {
            return NexusModsGameLookupParseResult.NotFound();
        }

        // Only exact token matches are accepted (a leading article may be omitted). Partial
        // matches such as "Hades" against "Hades II" are never treated as the requested game.
        var exactDomains = games
            .Where(game =>
            {
                // Normalize node names the same way as the requested name so trademark
                // marks and apostrophe variants in API data cannot defeat exact matching.
                var normalizedGameName =
                    NexusModsSearchRequestBuilder.NormalizeGameNameForLookup(game.Name);
                var gameTokens = ModSearchText.Tokenize(normalizedGameName);
                return namePhrases.Any(phrase => gameTokens.AsSpan().SequenceEqual(phrase));
            })
            .Select(game => game.Domain)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(domain => domain, StringComparer.Ordinal)
            .ToArray();

        return exactDomains.Length switch
        {
            0 => NexusModsGameLookupParseResult.NotFound(),
            1 => NexusModsGameLookupParseResult.Matched(exactDomains[0]),
            _ => NexusModsGameLookupParseResult.Ambiguous()
        };
    }
}

using System.Text.Json;

namespace DualSenseHub.ModSearch;

/// <summary>
/// Result of parsing the official GraphQL game lookup used to resolve Nexus Mods game domains.
/// </summary>
internal sealed record NexusModsGameLookupParseResult(
    bool IsValid,
    IReadOnlyList<string> Domains,
    string? ErrorMessage)
{
    public static NexusModsGameLookupParseResult Invalid(string errorMessage)
    {
        return new NexusModsGameLookupParseResult(false, [], errorMessage);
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

            return new NexusModsGameLookupParseResult(
                true,
                SelectDomains(games, requestedGameName),
                null);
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

    private static IReadOnlyList<string> SelectDomains(
        IReadOnlyList<(string Name, string Domain)> games,
        string? requestedGameName)
    {
        if (games.Count == 0)
        {
            return [];
        }

        if (string.IsNullOrWhiteSpace(requestedGameName))
        {
            return FinalizeDomains(games.Select(game => game.Domain));
        }

        var namePhrases = ModSearchText.GetGameNamePhrases(requestedGameName);
        if (namePhrases.Length == 0)
        {
            return [];
        }

        var matched = new List<(string Name, string Domain)>();
        var exact = new List<(string Name, string Domain)>();
        foreach (var game in games)
        {
            var gameTokens = ModSearchText.Tokenize(game.Name);
            if (!namePhrases.Any(phrase => ModSearchText.ContainsExactPhrase(gameTokens, phrase)))
            {
                continue;
            }

            matched.Add(game);
            if (namePhrases.Any(phrase => gameTokens.AsSpan().SequenceEqual(phrase)))
            {
                exact.Add(game);
            }
        }

        var selected = exact.Count > 0 ? exact : matched;
        return FinalizeDomains(selected.Select(game => game.Domain));
    }

    private static IReadOnlyList<string> FinalizeDomains(IEnumerable<string> domains)
    {
        return domains
            .Distinct(StringComparer.Ordinal)
            .OrderBy(domain => domain, StringComparer.Ordinal)
            .Take(NexusModsSearchRequestBuilder.MaxGameDomains)
            .ToArray();
    }
}

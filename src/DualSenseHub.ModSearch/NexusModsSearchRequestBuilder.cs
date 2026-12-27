using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DualSenseHub.ModSearch;

/// <summary>
/// Builds official Nexus Mods API request bodies. The v3 mod search endpoint accepts one
/// query string whose space-separated words must all appear in mod names, so the provider
/// uses the canonical two-word form that matches both "DualSense" and "Dual Sense".
/// </summary>
internal static class NexusModsSearchRequestBuilder
{
    public const string SearchQuery = "dual sense";
    public const string ExcludedAdultFilter = "exclude";
    public const string PageType = "page";
    public const int MaxGameDomains = 10;
    public const int GameLookupCount = 20;

    public static readonly string GameLookupQuery =
        "query NexusGameLookup($name: String!) { games(filter: { name: [{ value: $name, op: WILDCARD }] }, count: "
        + GameLookupCount.ToString(CultureInfo.InvariantCulture)
        + ") { nodes { name domainName } } }";

    public static string BuildGameLookupBody(string gameName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameName);

        return JsonSerializer.Serialize(new
        {
            query = GameLookupQuery,
            variables = new { name = gameName }
        });
    }

    public static string BuildSearchBody(int pageSize, IReadOnlyList<string>? gameDomains)
    {
        if (pageSize is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "Размер страницы Nexus Mods должен быть от 1 до 100.");
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("query", SearchQuery);
            writer.WriteStartObject("filters");
            writer.WriteString("adult", ExcludedAdultFilter);
            if (gameDomains is { Count: > 0 })
            {
                writer.WriteStartArray("games");
                foreach (var domain in gameDomains)
                {
                    if (!ModSearchUrl.TryValidateNexusGameDomain(domain, out _))
                    {
                        throw new ArgumentException("Некорректный домен игры Nexus Mods.", nameof(gameDomains));
                    }

                    writer.WriteStringValue(domain);
                }

                writer.WriteEndArray();
            }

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
}

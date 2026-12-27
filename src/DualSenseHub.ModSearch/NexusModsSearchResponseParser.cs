using System.Globalization;
using System.Text.Json;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModSearch;

/// <summary>
/// Result of parsing one Nexus Mods v3 mod search payload.
/// Individual malformed mod items are skipped and counted; a malformed envelope is rejected.
/// </summary>
internal sealed record NexusModsSearchParseResult(
    bool IsValid,
    IReadOnlyList<ModSearchCandidate> Candidates,
    int SkippedItems,
    string? ErrorMessage)
{
    public static NexusModsSearchParseResult Invalid(string errorMessage)
    {
        return new NexusModsSearchParseResult(false, [], 0, errorMessage);
    }
}

internal static class NexusModsSearchResponseParser
{
    private const int MaxTitleLength = 512;
    private const int MaxDescriptionLength = 4000;
    private const int MaxAuthorLength = 256;
    private const int MaxVersionLength = 128;
    private const int MaxTagLength = 64;

    public static NexusModsSearchParseResult Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return NexusModsSearchParseResult.Invalid("Nexus Mods вернул пустой ответ поиска.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return NexusModsSearchParseResult.Invalid("Nexus Mods вернул некорректный JSON поиска.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return NexusModsSearchParseResult.Invalid("Nexus Mods вернул ответ поиска неожиданного формата.");
            }

            if (root.TryGetProperty("meta", out var metaElement)
                && !IsValidMeta(metaElement))
            {
                return NexusModsSearchParseResult.Invalid("Nexus Mods вернул некорректные метаданные поиска.");
            }

            if (!root.TryGetProperty("data", out var dataElement)
                || dataElement.ValueKind != JsonValueKind.Object
                || !dataElement.TryGetProperty("mods", out var modsElement)
                || modsElement.ValueKind != JsonValueKind.Array)
            {
                return NexusModsSearchParseResult.Invalid("Nexus Mods вернул ответ поиска без списка результатов.");
            }

            var candidates = new List<ModSearchCandidate>();
            var skippedItems = 0;
            foreach (var item in modsElement.EnumerateArray())
            {
                var candidate = TryParseItem(item);
                if (candidate is null)
                {
                    skippedItems++;
                    continue;
                }

                candidates.Add(candidate);
            }

            if (modsElement.GetArrayLength() > 0 && candidates.Count == 0)
            {
                return NexusModsSearchParseResult.Invalid(
                    "Nexus Mods вернул результаты без корректных данных или ссылок.");
            }

            return new NexusModsSearchParseResult(true, candidates, skippedItems, null);
        }
    }

    private static bool IsValidMeta(JsonElement metaElement)
    {
        if (metaElement.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (metaElement.TryGetProperty("total_count", out var totalCountElement)
            && (!TryGetNonNegativeInt64(totalCountElement, out var totalCount) || totalCount < 0))
        {
            return false;
        }

        if (metaElement.TryGetProperty("page", out var pageElement)
            && (!TryGetNonNegativeInt64(pageElement, out var page) || page < 1))
        {
            return false;
        }

        if (metaElement.TryGetProperty("page_size", out var pageSizeElement)
            && (!TryGetNonNegativeInt64(pageSizeElement, out var pageSize) || pageSize < 1))
        {
            return false;
        }

        return true;
    }

    private static bool TryGetNonNegativeInt64(JsonElement element, out long value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number
            && element.TryGetInt64(out value)
            && value >= 0;
    }

    private static ModSearchCandidate? TryParseItem(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!item.TryGetProperty("game", out var gameElement)
            || gameElement.ValueKind != JsonValueKind.Object
            || !gameElement.TryGetProperty("domain_name", out var domainElement)
            || domainElement.ValueKind != JsonValueKind.String
            || !ModSearchUrl.TryValidateNexusGameDomain(domainElement.GetString(), out var domainName)
            || !item.TryGetProperty("game_scoped_id", out var scopedIdElement)
            || scopedIdElement.ValueKind != JsonValueKind.String
            || !ModSearchUrl.TryValidateNexusNumericId(scopedIdElement.GetString(), out var gameScopedId))
        {
            return null;
        }

        var sourceUrl = ModSearchUrl.BuildNexusModUrl(domainName, gameScopedId);
        if (!ModSearchUrl.TryValidateNexusModUrl(sourceUrl, out sourceUrl))
        {
            return null;
        }

        var title = ReadRequiredString(item, "name", MaxTitleLength);
        if (title is null)
        {
            return null;
        }

        var stableId = ReadStableId(item, domainName, gameScopedId);
        var gameName = ReadGameNameTag(gameElement);
        var tags = gameName is null ? Array.Empty<string>() : new[] { gameName };

        return new ModSearchCandidate
        {
            StableId = stableId,
            Title = title,
            Description = ReadOptionalString(item, "summary", MaxDescriptionLength, allowLineBreaks: true),
            SourceUrl = sourceUrl,
            DownloadUrl = null,
            Author = ReadAuthorName(item),
            Version = ReadOptionalString(item, "version", MaxVersionLength),
            UpdatedAt = ReadDate(item, "updated_at"),
            RepositoryActivityAt = null,
            Category = null,
            Tags = tags
        };
    }

    private static string ReadStableId(JsonElement item, string domainName, string gameScopedId)
    {
        if (item.TryGetProperty("id", out var idElement)
            && idElement.ValueKind == JsonValueKind.String
            && ModSearchUrl.TryValidateNexusNumericId(idElement.GetString(), out var compositeId))
        {
            return $"nexusmods:{compositeId}";
        }

        return $"nexusmods:{domainName}:{gameScopedId}";
    }

    private static string? ReadGameNameTag(JsonElement gameElement)
    {
        if (!gameElement.TryGetProperty("name", out var nameElement)
            || nameElement.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return NormalizeOptional(nameElement.GetString(), MaxTagLength);
    }

    private static string? ReadAuthorName(JsonElement item)
    {
        if (!item.TryGetProperty("author", out var authorElement)
            || authorElement.ValueKind != JsonValueKind.Object
            || !authorElement.TryGetProperty("name", out var nameElement)
            || nameElement.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return NormalizeOptional(nameElement.GetString(), MaxAuthorLength);
    }

    private static string? ReadRequiredString(JsonElement item, string propertyName, int maxLength)
    {
        if (!item.TryGetProperty(propertyName, out var element)
            || element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var raw = element.GetString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length > maxLength || trimmed.Any(char.IsControl))
        {
            return null;
        }

        return trimmed;
    }

    private static string? ReadOptionalString(
        JsonElement item,
        string propertyName,
        int maxLength,
        bool allowLineBreaks = false)
    {
        if (!item.TryGetProperty(propertyName, out var element)
            || element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return NormalizeOptional(element.GetString(), maxLength, allowLineBreaks);
    }

    private static string? NormalizeOptional(string? value, int maxLength, bool allowLineBreaks = false)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (ContainsDisallowedControl(trimmed, allowLineBreaks))
        {
            return null;
        }

        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }

    private static bool ContainsDisallowedControl(string value, bool allowLineBreaks)
    {
        foreach (var character in value)
        {
            if (allowLineBreaks && character is '\r' or '\n' or '\t')
            {
                continue;
            }

            if (char.IsControl(character))
            {
                return true;
            }
        }

        return false;
    }

    private static DateTimeOffset? ReadDate(JsonElement item, string propertyName)
    {
        if (!item.TryGetProperty(propertyName, out var element)
            || element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var raw = element.GetString();
        if (string.IsNullOrWhiteSpace(raw)
            || !DateTimeOffset.TryParse(
                raw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return null;
        }

        return parsed.ToUniversalTime();
    }
}

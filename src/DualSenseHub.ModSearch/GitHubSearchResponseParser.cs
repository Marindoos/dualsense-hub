using System.Text.Json;
using System.Globalization;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModSearch;

/// <summary>
/// Result of parsing one GitHub repository search payload.
/// Individual malformed repository items are skipped and counted; a malformed envelope is rejected.
/// </summary>
internal sealed record GitHubSearchParseResult(
    bool IsValid,
    IReadOnlyList<ModSearchCandidate> Candidates,
    int SkippedItems,
    bool IncompleteResults,
    string? ErrorMessage)
{
    public static GitHubSearchParseResult Invalid(string errorMessage)
    {
        return new GitHubSearchParseResult(false, [], 0, false, errorMessage);
    }
}

internal static class GitHubSearchResponseParser
{
    private const int MaxTitleLength = 512;
    private const int MaxDescriptionLength = 4000;
    private const int MaxAuthorLength = 256;
    private const int MaxTagLength = 64;
    private const int MaxTags = 20;

    public static GitHubSearchParseResult Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return GitHubSearchParseResult.Invalid("GitHub вернул пустой ответ поиска.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return GitHubSearchParseResult.Invalid("GitHub вернул некорректный JSON поиска.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return GitHubSearchParseResult.Invalid("GitHub вернул ответ поиска неожиданного формата.");
            }

            if (root.TryGetProperty("total_count", out var totalCountElement)
                && (totalCountElement.ValueKind != JsonValueKind.Number
                    || !totalCountElement.TryGetInt64(out var totalCount)
                    || totalCount < 0))
            {
                return GitHubSearchParseResult.Invalid("GitHub вернул некорректное количество результатов поиска.");
            }

            var incompleteResults = false;
            if (root.TryGetProperty("incomplete_results", out var incompleteElement))
            {
                if (incompleteElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return GitHubSearchParseResult.Invalid("GitHub вернул некорректный признак неполных результатов.");
                }

                incompleteResults = incompleteElement.GetBoolean();
            }

            if (!root.TryGetProperty("items", out var itemsElement)
                || itemsElement.ValueKind != JsonValueKind.Array)
            {
                return GitHubSearchParseResult.Invalid("GitHub вернул ответ поиска без списка результатов.");
            }

            var candidates = new List<ModSearchCandidate>();
            var skippedItems = 0;
            foreach (var item in itemsElement.EnumerateArray())
            {
                var candidate = TryParseItem(item);
                if (candidate is null)
                {
                    skippedItems++;
                    continue;
                }

                candidates.Add(candidate);
            }

            if (itemsElement.GetArrayLength() > 0 && candidates.Count == 0)
            {
                return GitHubSearchParseResult.Invalid(
                    "GitHub вернул результаты без корректных данных или ссылок.");
            }

            return new GitHubSearchParseResult(
                true,
                candidates,
                skippedItems,
                incompleteResults,
                null);
        }
    }

    private static ModSearchCandidate? TryParseItem(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!item.TryGetProperty("html_url", out var htmlUrlElement)
            || htmlUrlElement.ValueKind != JsonValueKind.String
            || !ModSearchUrl.TryValidateGitHubRepoUrl(htmlUrlElement.GetString(), out var sourceUrl))
        {
            return null;
        }

        var title = ReadRequiredString(item, "full_name", MaxTitleLength)
            ?? ReadRequiredString(item, "name", MaxTitleLength);
        if (title is null)
        {
            return null;
        }

        var stableId = ReadStableId(item) ?? BuildStableIdFromUrl(sourceUrl);
        var author = ReadOwnerLogin(item)
            ?? ReadGitHubOwnerFromUrl(sourceUrl);

        return new ModSearchCandidate
        {
            StableId = stableId,
            Title = title,
            Description = ReadOptionalString(item, "description", MaxDescriptionLength, allowLineBreaks: true),
            SourceUrl = sourceUrl,
            DownloadUrl = null,
            Author = author,
            Version = null,
            UpdatedAt = null,
            RepositoryActivityAt = ReadDate(item, "pushed_at") ?? ReadDate(item, "updated_at"),
            Category = null,
            Tags = ReadTags(item)
        };
    }

    private static string? ReadStableId(JsonElement item)
    {
        if (!item.TryGetProperty("id", out var idElement)
            || idElement.ValueKind != JsonValueKind.Number
            || !idElement.TryGetInt64(out var repositoryId)
            || repositoryId <= 0)
        {
            return null;
        }

        return $"github:{repositoryId.ToString(CultureInfo.InvariantCulture)}";
    }

    private static string? ReadOwnerLogin(JsonElement item)
    {
        if (!item.TryGetProperty("owner", out var ownerElement)
            || ownerElement.ValueKind != JsonValueKind.Object
            || !ownerElement.TryGetProperty("login", out var loginElement)
            || loginElement.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return NormalizeOptional(loginElement.GetString(), MaxAuthorLength);
    }

    private static string BuildStableIdFromUrl(string sourceUrl)
    {
        var slug = string.Join('/', ReadGitHubPathSegments(sourceUrl)).ToLowerInvariant();
        return $"github:{slug}";
    }

    private static string? ReadGitHubOwnerFromUrl(string sourceUrl)
    {
        var segments = ReadGitHubPathSegments(sourceUrl);
        return segments.Length == 2
            ? NormalizeOptional(segments[0], MaxAuthorLength)
            : null;
    }

    private static string[] ReadGitHubPathSegments(string sourceUrl)
    {
        if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri))
        {
            return [];
        }

        return uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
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

        return parsed;
    }

    private static IReadOnlyList<string> ReadTags(JsonElement item)
    {
        var tags = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddTag(string? raw)
        {
            if (tags.Count >= MaxTags)
            {
                return;
            }

            var tag = NormalizeOptional(raw, MaxTagLength);
            if (tag is not null && seen.Add(tag))
            {
                tags.Add(tag);
            }
        }

        if (item.TryGetProperty("language", out var languageElement)
            && languageElement.ValueKind == JsonValueKind.String)
        {
            AddTag(languageElement.GetString());
        }

        if (item.TryGetProperty("topics", out var topicsElement)
            && topicsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var topic in topicsElement.EnumerateArray())
            {
                if (tags.Count >= MaxTags)
                {
                    break;
                }

                if (topic.ValueKind == JsonValueKind.String)
                {
                    AddTag(topic.GetString());
                }
            }
        }

        return tags;
    }
}

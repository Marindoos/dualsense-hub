using System.Globalization;
using System.Text;

namespace DualSenseHub.ModSearch;

internal static class ModSearchUrl
{
    public const int MaxLength = 2048;

    public static bool TryValidateHttpUrl(string? value, out string trimmedUrl, out Uri? uri)
    {
        trimmedUrl = string.Empty;
        uri = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > MaxLength)
        {
            return false;
        }

        if (trimmed.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
        {
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrEmpty(parsed.Host) || !string.IsNullOrEmpty(parsed.UserInfo))
        {
            return false;
        }

        trimmedUrl = trimmed;
        uri = parsed;
        return true;
    }

    public static bool TryValidateGitHubRepoUrl(string? value, out string trimmedUrl)
    {
        trimmedUrl = string.Empty;
        if (!TryValidateHttpUrl(value, out var validated, out var uri) || uri is null)
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 2 || segments.Any(segment => segment is "." or ".."))
        {
            return false;
        }

        trimmedUrl = validated;
        return true;
    }

    public static bool TryValidateNexusGameDomain(string? value, out string domain)
    {
        domain = string.Empty;
        if (string.IsNullOrEmpty(value) || value.Length > 64)
        {
            return false;
        }

        if (value[0] == '-' || value[^1] == '-')
        {
            return false;
        }

        foreach (var character in value)
        {
            if (character is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'))
            {
                return false;
            }
        }

        domain = value;
        return true;
    }

    public static bool TryValidateNexusNumericId(string? value, out string id)
    {
        id = string.Empty;
        if (string.IsNullOrEmpty(value) || value.Length > 20 || value[0] is < '1' or > '9')
        {
            return false;
        }

        foreach (var character in value)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        id = value;
        return true;
    }

    public static bool TryValidateNexusModUrl(string? value, out string trimmedUrl)
    {
        trimmedUrl = string.Empty;
        if (!TryValidateHttpUrl(value, out var validated, out var uri) || uri is null)
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(uri.Host, "www.nexusmods.com", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        var schemeSeparator = validated.IndexOf("://", StringComparison.Ordinal);
        var pathStart = validated.IndexOf('/', schemeSeparator + 3);
        if (pathStart < 0)
        {
            return false;
        }

        // Validate the path as written instead of Uri.AbsolutePath, which silently collapses
        // dot segments and duplicate slashes before the validation can see them.
        var rawPath = validated[pathStart..];
        if (rawPath.EndsWith('/'))
        {
            rawPath = rawPath[..^1];
        }

        if (rawPath.Length < 2 || rawPath[0] != '/')
        {
            return false;
        }

        var rawSegments = rawPath[1..].Split('/');
        if (rawSegments.Length != 3
            || !string.Equals(rawSegments[1], "mods", StringComparison.Ordinal)
            || !TryValidateNexusGameDomain(rawSegments[0], out _)
            || !TryValidateNexusNumericId(rawSegments[2], out _))
        {
            return false;
        }

        trimmedUrl = validated;
        return true;
    }

    public static string BuildNexusModUrl(string domain, string gameScopedId)
    {
        return $"https://www.nexusmods.com/{domain}/mods/{gameScopedId}";
    }

    public static string CanonicalKey(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return url;
        }

        var builder = new StringBuilder();
        builder.Append(uri.Scheme.ToLowerInvariant()).Append("://").Append(uri.Host.ToLowerInvariant());
        if (!uri.IsDefaultPort)
        {
            builder.Append(':').Append(uri.Port.ToString(CultureInfo.InvariantCulture));
        }

        var path = uri.AbsolutePath;
        if (string.IsNullOrEmpty(path))
        {
            path = "/";
        }

        path = path.TrimEnd('/');
        if (path.Length == 0)
        {
            path = "/";
        }

        if (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            path = path.ToLowerInvariant();
        }

        builder.Append(path);
        if (!string.IsNullOrEmpty(uri.Query))
        {
            builder.Append(uri.Query);
        }

        return builder.ToString();
    }
}

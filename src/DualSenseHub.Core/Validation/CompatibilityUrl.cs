namespace DualSenseHub.Core.Validation;

/// <summary>
/// URL rule shared by the compatibility catalog importer and the local-catalog search path.
/// Using the same rule guarantees that a URL accepted into the local catalog stays searchable.
/// Ordinary spaces are allowed; userinfo and control characters are rejected.
/// </summary>
public static class CompatibilityUrl
{
    public const int MaxLength = 2048;

    /// <summary>
    /// Validates an absolute http/https URL of at most <see cref="MaxLength"/> characters,
    /// without userinfo or control characters. Returns the trimmed URL as it is stored in the catalog.
    /// </summary>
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

        if (trimmed.Any(char.IsControl))
        {
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(parsed.UserInfo))
        {
            return false;
        }

        trimmedUrl = trimmed;
        uri = parsed;
        return true;
    }
}

namespace DualSenseHub.Core.Models;

/// <summary>
/// Explicit notation for non-ordinary game version identifiers. Steam stores a numeric build id
/// in app manifests; it is not a game version such as <c>1.31</c>. The scanner records it with
/// the <c>build:</c> prefix (for example <c>build:14523678</c>) so the plan can compare builds
/// only with explicitly marked build values and report that an ordinary version check was not
/// possible otherwise.
/// </summary>
public static class GameVersionFormat
{
    public const string BuildIdPrefix = "build:";

    public static bool IsExplicitBuildId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        return trimmed.StartsWith(BuildIdPrefix, StringComparison.OrdinalIgnoreCase)
            && trimmed.Length > BuildIdPrefix.Length;
    }

    public static string? FormatSteamBuildId(string? buildId)
    {
        if (string.IsNullOrWhiteSpace(buildId))
        {
            return null;
        }

        var trimmed = buildId.Trim();
        var id = trimmed.StartsWith(BuildIdPrefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed[BuildIdPrefix.Length..].Trim()
            : trimmed;
        return id.Length == 0 ? null : BuildIdPrefix + id;
    }
}

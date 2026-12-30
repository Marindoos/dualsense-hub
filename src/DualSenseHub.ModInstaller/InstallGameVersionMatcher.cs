using System.Globalization;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModInstaller;

internal enum GameVersionCompatibility
{
    Matched,
    Mismatch,
    NotCheckable
}

/// <summary>
/// Small deterministic matcher for catalog <c>supported_game_versions</c> values.
/// Comma/semicolon-separated entries may be exact versions or inclusive dotted-numeric ranges
/// such as <c>1.0-1.2</c>. Explicit Steam build ids (<c>build:14523678</c>) are compared only
/// with explicitly marked build entries; when one side is a build and the other has no
/// comparable build entries, the result is <see cref="GameVersionCompatibility.NotCheckable"/>
/// instead of a false compatibility mismatch. Free-form entries that do not match are never
/// treated as proof of compatibility.
/// </summary>
internal static class InstallGameVersionMatcher
{
    public static GameVersionCompatibility Evaluate(string installedVersion, string supportedVersions)
    {
        var installed = installedVersion.Trim();
        var tokens = supportedVersions.Split(
            [',', ';'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (GameVersionFormat.IsExplicitBuildId(installed))
        {
            var buildTokens = tokens
                .Where(GameVersionFormat.IsExplicitBuildId)
                .ToArray();
            if (buildTokens.Length == 0)
            {
                return GameVersionCompatibility.NotCheckable;
            }

            return buildTokens.Any(token =>
                string.Equals(token, installed, StringComparison.OrdinalIgnoreCase))
                    ? GameVersionCompatibility.Matched
                    : GameVersionCompatibility.Mismatch;
        }

        var versionTokens = tokens
            .Where(token => !GameVersionFormat.IsExplicitBuildId(token))
            .ToArray();
        if (versionTokens.Length == 0 && tokens.Length > 0)
        {
            return GameVersionCompatibility.NotCheckable;
        }

        foreach (var token in versionTokens)
        {
            if (string.Equals(token, installed, StringComparison.OrdinalIgnoreCase))
            {
                return GameVersionCompatibility.Matched;
            }

            if (TryParseRange(token, out var minimum, out var maximum)
                && TryParseDottedNumber(installed, out var installedParts)
                && Compare(installedParts, minimum) >= 0
                && Compare(installedParts, maximum) <= 0)
            {
                return GameVersionCompatibility.Matched;
            }
        }

        return GameVersionCompatibility.Mismatch;
    }

    private static bool TryParseRange(string token, out int[] minimum, out int[] maximum)
    {
        minimum = [];
        maximum = [];
        var separator = token.IndexOf('-');
        if (separator <= 0 || separator != token.LastIndexOf('-'))
        {
            return false;
        }

        var left = token[..separator].Trim();
        var right = token[(separator + 1)..].Trim();
        return TryParseDottedNumber(left, out minimum)
            && TryParseDottedNumber(right, out maximum);
    }

    private static bool TryParseDottedNumber(string value, out int[] parts)
    {
        parts = [];
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        var segments = value.Split('.');
        var parsed = new int[segments.Length];
        for (var index = 0; index < segments.Length; index++)
        {
            if (segments[index].Length == 0
                || !int.TryParse(
                    segments[index],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out parsed[index]))
            {
                return false;
            }
        }

        parts = parsed;
        return true;
    }

    private static int Compare(int[] left, int[] right)
    {
        var length = Math.Max(left.Length, right.Length);
        for (var index = 0; index < length; index++)
        {
            var leftPart = index < left.Length ? left[index] : 0;
            var rightPart = index < right.Length ? right[index] : 0;
            var comparison = leftPart.CompareTo(rightPart);
            if (comparison != 0)
            {
                return comparison;
            }
        }

        return 0;
    }
}

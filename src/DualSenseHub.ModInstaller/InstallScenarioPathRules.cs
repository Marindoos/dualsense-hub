namespace DualSenseHub.ModInstaller;

/// <summary>
/// Path rules shared by archive source paths and game-relative target paths in install scenarios.
/// Paths are lexical only: archive inspection and resolving against the real game root happen later,
/// using the same validation as an additional guard.
/// </summary>
public static class InstallScenarioPathRules
{
    public const int MaxPathLength = 240;
    public const int MaxSegmentLength = 100;
    public const int MaxDepth = 16;

    private static readonly char[] ForbiddenWindowsCharacters = [':', '<', '>', '"', '|', '?', '*'];

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "LPT¹", "LPT²", "LPT³",
        "CONIN$", "CONOUT$"
    };

    /// <summary>
    /// Validates a non-empty relative file path that stays below a fixed root.
    /// Only forward slashes are accepted; traversal, absolute/drive/UNC paths, Windows device names,
    /// alternate data streams, control characters, trailing dots/spaces, and oversized paths are rejected.
    /// </summary>
    public static bool TryValidateRelativePath(string? value, out string normalizedPath, out string error)
    {
        normalizedPath = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(value))
        {
            error = "Путь не должен быть пустым.";
            return false;
        }

        if (value.Length > MaxPathLength)
        {
            error = $"Длина пути не должна превышать {MaxPathLength} символов.";
            return false;
        }

        if (value.Any(char.IsControl))
        {
            error = "Путь не должен содержать управляющие символы.";
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            error = "Путь не должен содержать пробелы в начале или в конце.";
            return false;
        }

        if (value.Contains('\\'))
        {
            error = "Путь должен использовать только разделитель '/'.";
            return false;
        }

        if (value[0] == '/')
        {
            error = "Путь должен быть относительным и не начинаться с '/'.";
            return false;
        }

        if (value[^1] == '/')
        {
            error = "Путь должен указывать на файл и не заканчиваться на '/'.";
            return false;
        }

        if (value.IndexOfAny(ForbiddenWindowsCharacters) >= 0)
        {
            error = "Путь содержит недопустимый для Windows символ (':', '<', '>', '\"', '|', '?' или '*').";
            return false;
        }

        var segments = value.Split('/');
        if (segments.Any(segment => segment.Length == 0))
        {
            error = "Путь не должен содержать пустые сегменты.";
            return false;
        }

        if (segments.Length > MaxDepth)
        {
            error = $"Глубина пути не должна превышать {MaxDepth} сегментов.";
            return false;
        }

        foreach (var segment in segments)
        {
            if (segment.Length > MaxSegmentLength)
            {
                error = $"Длина сегмента пути не должна превышать {MaxSegmentLength} символов.";
                return false;
            }

            if (segment is "." or "..")
            {
                error = "Сегменты '.' и '..' запрещены: выход за пределы корневой папки недопустим.";
                return false;
            }

            if (segment[0] == ' ' || segment[^1] == ' ' || segment[^1] == '.')
            {
                error = "Сегмент пути не должен начинаться с пробела или заканчиваться пробелом либо точкой.";
                return false;
            }

            var deviceName = segment.Split('.', 2)[0].TrimEnd(' ');
            if (ReservedDeviceNames.Contains(deviceName))
            {
                error = $"Сегмент пути \"{segment}\" использует зарезервированное имя устройства Windows.";
                return false;
            }
        }

        normalizedPath = value;
        return true;
    }
}

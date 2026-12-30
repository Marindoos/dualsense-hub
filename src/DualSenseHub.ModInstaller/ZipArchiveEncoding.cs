using System.Text;

namespace DualSenseHub.ModInstaller;

/// <summary>
/// Explicit entry-name encoding for ZIP entries without the UTF-8 general-purpose bit.
/// CP437 is the ZIP specification fallback and, unlike the system default code page,
/// preserves every byte value as a distinct character.
/// </summary>
internal static class ZipArchiveEncoding
{
    private static readonly Encoding Cp437 = CreateCp437();

    public static Encoding EntryNameEncoding => Cp437;

    private static Encoding CreateCp437()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(437);
    }
}

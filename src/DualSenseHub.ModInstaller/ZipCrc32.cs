namespace DualSenseHub.ModInstaller;

/// <summary>
/// Standard IEEE 802.3 CRC-32 used by ZIP entries. The update method takes the pre-inverted
/// running value (starting at 0xFFFFFFFF); invert the final value before comparing with ZipArchiveEntry.Crc32.
/// </summary>
internal static class ZipCrc32
{
    private static readonly uint[] Table = CreateTable();

    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var value in data)
        {
            crc = Table[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] CreateTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0
                    ? (value >> 1) ^ 0xEDB88320u
                    : value >> 1;
            }

            table[index] = value;
        }

        return table;
    }
}

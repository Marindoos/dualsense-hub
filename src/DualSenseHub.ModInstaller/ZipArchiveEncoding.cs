using System.Text;

namespace DualSenseHub.ModInstaller;

/// <summary>
/// Entry-name encoding for ZIP entries without the UTF-8 general-purpose bit.
/// Strict UTF-8 is attempted first so archives created by tools that write UTF-8 names without
/// setting the flag (for example some Linux <c>zip</c> versions) still match their scenario
/// sources. Invalid UTF-8 byte sequences fall back to CP437, the ZIP specification fallback that,
/// unlike the system default code page, preserves every byte value as a distinct character.
/// </summary>
internal static class ZipArchiveEncoding
{
    public static Encoding EntryNameEncoding { get; } = new Utf8ThenCp437Encoding();

    private sealed class Utf8ThenCp437Encoding : Encoding
    {
        private static readonly UTF8Encoding StrictUtf8 = new(
            encoderShouldEmitUTF8Identifier: false,
            throwOnInvalidBytes: true);

        private static readonly Encoding Cp437 = CreateCp437();

        public Utf8ThenCp437Encoding()
            : base(StrictUtf8.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
        {
        }

        public override string EncodingName => "UTF-8 with CP437 fallback";

        public override int GetByteCount(char[] chars, int index, int count)
        {
            return Cp437.GetByteCount(chars, index, count);
        }

        public override int GetBytes(char[] chars, int index, int count, byte[] bytes, int byteIndex)
        {
            return Cp437.GetBytes(chars, index, count, bytes, byteIndex);
        }

        public override int GetCharCount(byte[] bytes, int index, int count)
        {
            return Decode(bytes.AsSpan(index, count)).Length;
        }

        public override int GetCharCount(ReadOnlySpan<byte> bytes)
        {
            return Decode(bytes).Length;
        }

        public override int GetChars(byte[] bytes, int index, int count, char[] chars, int charIndex)
        {
            var decoded = Decode(bytes.AsSpan(index, count));
            if (charIndex < 0 || charIndex > chars.Length || decoded.Length > chars.Length - charIndex)
            {
                throw new ArgumentException("Недостаточно места в буфере для имени записи ZIP.", nameof(chars));
            }

            decoded.CopyTo(0, chars, charIndex, decoded.Length);
            return decoded.Length;
        }

        public override int GetChars(ReadOnlySpan<byte> bytes, Span<char> chars)
        {
            var decoded = Decode(bytes);
            if (decoded.Length > chars.Length)
            {
                throw new ArgumentException("Недостаточно места в буфере для имени записи ZIP.", nameof(chars));
            }

            decoded.AsSpan().CopyTo(chars);
            return decoded.Length;
        }

        public override int GetMaxByteCount(int charCount)
        {
            return Cp437.GetMaxByteCount(charCount);
        }

        public override int GetMaxCharCount(int byteCount)
        {
            return Math.Max(StrictUtf8.GetMaxCharCount(byteCount), Cp437.GetMaxCharCount(byteCount));
        }

        public override string GetString(byte[] bytes, int index, int count)
        {
            ArgumentNullException.ThrowIfNull(bytes);
            return Decode(bytes.AsSpan(index, count));
        }

        public override object Clone()
        {
            return new Utf8ThenCp437Encoding();
        }

        private static string Decode(ReadOnlySpan<byte> bytes)
        {
            try
            {
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Cp437.GetString(bytes);
            }
        }

        private static Encoding CreateCp437()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(437);
        }
    }
}

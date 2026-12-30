using System.Buffers.Binary;
using System.IO.Compression;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModInstaller;

internal enum ZipArchiveInspectionResult
{
    Valid,
    UnsupportedFormat,
    Corrupted,
    UncompressedLimitExceeded,
    TooManyEntries,
    StorageError
}

/// <summary>
/// Structural and integrity validation of the documented archive format: a single-disk, single-file
/// standard ZIP archive starting with a ZIP local file header or empty-archive signature, with no
/// ZIP64 end records, with unencrypted entries using only Store/Deflate whose decompressed bytes
/// match declared sizes and CRC-32 values, and whose local file headers agree with the central
/// directory on entry name and compression method.
/// This step only reads/decompresses entries to discard; archive path rules, file types,
/// duplicate/conflict detection, and extraction are enforced separately by ModArchiveStagingService.
/// </summary>
internal static class ZipArchiveFormatInspector
{
    private const int BufferSize = 80 * 1024;

    private const ushort StoreMethod = 0;
    private const ushort DeflateMethod = 8;

    public static async Task<ZipArchiveInspectionResult> InspectAsync(
        string archivePath,
        CancellationToken cancellationToken)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(
                archivePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ZipArchiveInspectionResult.StorageError;
        }

        await using (stream.ConfigureAwait(false))
        {
            return await InspectStreamAsync(stream, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Validates an already open stream (for example the held, hashed archive stream owned by
    /// ModArchiveStagingService) so the archive file is not reopened by path between validation steps.
    /// The stream is not disposed and its position is left unspecified.
    /// </summary>
    public static Task<ZipArchiveInspectionResult> InspectAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return InspectStreamAsync(stream, cancellationToken);
    }

    private static async Task<ZipArchiveInspectionResult> InspectStreamAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        try
        {
            stream.Position = 0;
            if (stream.Length < 4)
            {
                return ZipArchiveInspectionResult.UnsupportedFormat;
            }

            var signature = new byte[4];
            stream.ReadExactly(signature);
            var hasLocalFileHeader = signature[0] == 0x50
                && signature[1] == 0x4B
                && signature[2] == 0x03
                && signature[3] == 0x04;
            var isEmptyArchive = signature[0] == 0x50
                && signature[1] == 0x4B
                && signature[2] == 0x05
                && signature[3] == 0x06;
            if (!hasLocalFileHeader && !isEmptyArchive)
            {
                return ZipArchiveInspectionResult.UnsupportedFormat;
            }

            var directory = CheckCentralDirectory(stream, cancellationToken);
            if (directory != ZipArchiveInspectionResult.Valid)
            {
                return directory;
            }

            stream.Position = 0;
            using var archive = new ZipArchive(
                stream,
                ZipArchiveMode.Read,
                leaveOpen: true,
                entryNameEncoding: ZipArchiveEncoding.EntryNameEncoding);

            long declaredUncompressedBytes = 0;
            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.IsEncrypted)
                {
                    return ZipArchiveInspectionResult.UnsupportedFormat;
                }

                var declaredLength = entry.Length;
                if (declaredLength < 0
                    || declaredUncompressedBytes
                        > ModArchiveContract.MaxUncompressedValidationBytes - declaredLength)
                {
                    return ZipArchiveInspectionResult.UncompressedLimitExceeded;
                }

                declaredUncompressedBytes += declaredLength;
            }

            var buffer = new byte[BufferSize];
            long actualUncompressedBytes = 0;
            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Stream entryStream;
                try
                {
                    entryStream = await entry
                        .OpenAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
                {
                    return ZipArchiveInspectionResult.Corrupted;
                }

                await using (entryStream.ConfigureAwait(false))
                {
                    uint crc = 0xFFFFFFFF;
                    long entryBytes = 0;
                    while (true)
                    {
                        int bytesRead;
                        try
                        {
                            bytesRead = await entryStream
                                .ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                                .ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                            when (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception exception)
                            when (exception is InvalidDataException
                                or NotSupportedException
                                or IOException)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            return ZipArchiveInspectionResult.Corrupted;
                        }

                        if (bytesRead == 0)
                        {
                            break;
                        }

                        if (actualUncompressedBytes
                            > ModArchiveContract.MaxUncompressedValidationBytes - bytesRead)
                        {
                            return ZipArchiveInspectionResult.UncompressedLimitExceeded;
                        }

                        actualUncompressedBytes += bytesRead;
                        entryBytes += bytesRead;
                        if (entryBytes > entry.Length)
                        {
                            return ZipArchiveInspectionResult.Corrupted;
                        }

                        crc = ZipCrc32.Update(crc, buffer.AsSpan(0, bytesRead));
                    }

                    crc ^= 0xFFFFFFFF;
                    if (entryBytes != entry.Length || crc != entry.Crc32)
                    {
                        return ZipArchiveInspectionResult.Corrupted;
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return ZipArchiveInspectionResult.Valid;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
            when (exception is InvalidDataException
                or NotSupportedException
                or ArgumentException
                or IOException
                or ObjectDisposedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ZipArchiveInspectionResult.Corrupted;
        }
    }

    /// <summary>
    /// Validates the end-of-central-directory record and counts central directory headers without
    /// materializing them, because ZipArchive loads every entry at once.
    /// ZIP64 locator/end records are rejected even when the legacy EOCD fields do not overflow,
    /// and only single-disk archives are supported. Offset/size bounds are checked in 64-bit
    /// arithmetic so they cannot wrap around. Only Store and Deflate methods are allowed, and each
    /// local file header must agree with the central directory on compression method and raw name.
    /// </summary>
    private static ZipArchiveInspectionResult CheckCentralDirectory(
        Stream stream,
        CancellationToken cancellationToken)
    {
        const int EndRecordSize = 22;
        const int HeaderSize = 46;
        const int LocalHeaderSize = 30;
        const int Zip64LocatorSize = 20;

        var tail = new byte[(int)Math.Min(stream.Length, ushort.MaxValue + EndRecordSize)];
        var tailStart = stream.Length - tail.Length;
        stream.Position = tailStart;
        stream.ReadExactly(tail);

        // Same record ZipArchive picks: the last signature, additionally required to end the file.
        var index = tail.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        if (index < 0 || index > tail.Length - EndRecordSize)
        {
            return ZipArchiveInspectionResult.Corrupted;
        }

        var record = tail.AsSpan(index);
        if (BinaryPrimitives.ReadUInt16LittleEndian(record[20..]) != record.Length - EndRecordSize)
        {
            return ZipArchiveInspectionResult.Corrupted;
        }

        var endRecordPosition = tailStart + index;

        // A ZIP64 locator precedes the EOCD record. Reject it even when all legacy EOCD fields
        // still fit into their 16/32-bit slots and therefore do not look like sentinels.
        if (endRecordPosition >= Zip64LocatorSize)
        {
            var locatorSignature = new byte[4];
            stream.Position = endRecordPosition - Zip64LocatorSize;
            stream.ReadExactly(locatorSignature);
            if (locatorSignature.AsSpan().SequenceEqual("PK\u0006\u0007"u8))
            {
                return ZipArchiveInspectionResult.UnsupportedFormat;
            }
        }

        var disk = BinaryPrimitives.ReadUInt16LittleEndian(record[4..]);
        var directoryDisk = BinaryPrimitives.ReadUInt16LittleEndian(record[6..]);
        var entriesOnDisk = BinaryPrimitives.ReadUInt16LittleEndian(record[8..]);
        var entries = BinaryPrimitives.ReadUInt16LittleEndian(record[10..]);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
        if (disk == ushort.MaxValue
            || directoryDisk == ushort.MaxValue
            || entriesOnDisk == ushort.MaxValue
            || entries == ushort.MaxValue
            || size == uint.MaxValue
            || offset == uint.MaxValue)
        {
            return ZipArchiveInspectionResult.UnsupportedFormat;
        }

        // The documented format is a single-disk archive: both disk numbers must be zero and all
        // entries must reside on that same disk.
        if (disk != 0 || directoryDisk != 0 || entriesOnDisk != entries)
        {
            return ZipArchiveInspectionResult.UnsupportedFormat;
        }

        if (entries > ModArchiveContract.MaxArchiveEntries)
        {
            return ZipArchiveInspectionResult.TooManyEntries;
        }

        if (offset > endRecordPosition)
        {
            return ZipArchiveInspectionResult.Corrupted;
        }

        // Compute the directory end in 64-bit arithmetic: uint + uint never overflows long.
        var directoryOffset = (long)offset;
        var directoryEnd = directoryOffset + size;
        if (directoryEnd != endRecordPosition)
        {
            return ZipArchiveInspectionResult.Corrupted;
        }

        if (size > ModArchiveContract.MaxCentralDirectoryBytes)
        {
            return ZipArchiveInspectionResult.TooManyEntries;
        }

        // The declared count is not trusted: walk the headers the same way ZipArchive reads them,
        // staying strictly within the declared central directory bounds.
        var header = new byte[HeaderSize];
        var localHeader = new byte[LocalHeaderSize];
        long position = directoryOffset;
        var count = 0;
        while (position < directoryEnd)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (directoryEnd - position < HeaderSize)
            {
                return ZipArchiveInspectionResult.Corrupted;
            }

            stream.Position = position;
            stream.ReadExactly(header);
            if (!header.AsSpan(0, 4).SequenceEqual("PK\u0001\u0002"u8))
            {
                return ZipArchiveInspectionResult.Corrupted;
            }

            if (BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(34)) != 0)
            {
                return ZipArchiveInspectionResult.UnsupportedFormat;
            }

            var method = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(10));
            if (method is not (StoreMethod or DeflateMethod))
            {
                return ZipArchiveInspectionResult.UnsupportedFormat;
            }

            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28));
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(30));
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(32));
            var entrySize = HeaderSize + nameLength + extraLength + commentLength;
            if (entrySize > directoryEnd - position)
            {
                return ZipArchiveInspectionResult.Corrupted;
            }

            var centralName = new byte[nameLength];
            stream.ReadExactly(centralName);

            var localHeaderOffset = (long)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(42));
            if (localHeaderOffset > directoryOffset
                || localHeaderOffset + LocalHeaderSize > directoryOffset)
            {
                return ZipArchiveInspectionResult.Corrupted;
            }

            stream.Position = localHeaderOffset;
            stream.ReadExactly(localHeader);
            if (!localHeader.AsSpan(0, 4).SequenceEqual("PK\u0003\u0004"u8))
            {
                return ZipArchiveInspectionResult.Corrupted;
            }

            var localMethod = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.AsSpan(8));
            var localNameLength = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.AsSpan(26));
            if (localMethod != method || localNameLength != nameLength)
            {
                return ZipArchiveInspectionResult.Corrupted;
            }

            if (localHeaderOffset + LocalHeaderSize + localNameLength > directoryOffset)
            {
                return ZipArchiveInspectionResult.Corrupted;
            }

            var localName = new byte[localNameLength];
            stream.ReadExactly(localName);
            if (!localName.AsSpan().SequenceEqual(centralName))
            {
                return ZipArchiveInspectionResult.Corrupted;
            }

            count++;
            position += entrySize;
            if (count > ModArchiveContract.MaxArchiveEntries
                || position - directoryOffset > ModArchiveContract.MaxCentralDirectoryBytes)
            {
                return ZipArchiveInspectionResult.TooManyEntries;
            }
        }

        return count == entries && position == directoryEnd
            ? ZipArchiveInspectionResult.Valid
            : ZipArchiveInspectionResult.Corrupted;
    }
}

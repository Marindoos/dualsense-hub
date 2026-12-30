using System.IO.Compression;
using System.Security.Cryptography;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using DualSenseHub.Core.Validation;

namespace DualSenseHub.ModInstaller;

/// <summary>
/// Revalidates the downloaded archive hash and controlled scenario, validates every central-directory
/// ZIP entry path/type/conflict, and extracts only regular files referenced by copy_file actions into
/// a unique temporary staging directory. It never reads a scenario from the archive, never changes
/// game files, never creates backups, and never executes scenario actions.
/// </summary>
public sealed class ModArchiveStagingService : IModArchiveStagingService
{
    private const int BufferSize = 80 * 1024;

    private readonly string _temporaryRoot;
    private readonly long _maxExtractedBytes;
    private readonly Func<string, Stream> _createStagingFile;

    public ModArchiveStagingService(ModArchiveStagingOptions? options = null)
        : this(options, null)
    {
    }

    // Internal so tests can inject a failing/cancelling stream for cleanup checks.
    internal ModArchiveStagingService(
        ModArchiveStagingOptions? options,
        Func<string, Stream>? createStagingFile)
    {
        var effectiveOptions = options ?? new ModArchiveStagingOptions();
        if (string.IsNullOrWhiteSpace(effectiveOptions.TemporaryRoot)
            || !Path.IsPathFullyQualified(effectiveOptions.TemporaryRoot))
        {
            throw new ArgumentException(
                "Временный каталог staging должен быть абсолютным путём.",
                nameof(options));
        }

        if (effectiveOptions.MaxExtractedBytes <= 0
            || effectiveOptions.MaxExtractedBytes > ModArchiveContract.MaxStagedExtractionBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"Лимит извлечения должен быть положительным и не превышать {ModArchiveContract.MaxStagedExtractionBytes} байт.");
        }

        _temporaryRoot = Path.GetFullPath(effectiveOptions.TemporaryRoot);
        _maxExtractedBytes = effectiveOptions.MaxExtractedBytes;
        _createStagingFile = createStagingFile ?? CreateStagingFile;
    }

    private static Stream CreateStagingFile(string path)
    {
        return new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    public async Task<ModArchiveStagingResult> StageAsync(
        ModArchiveDownloadResult downloadResult,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(downloadResult);
        cancellationToken.ThrowIfCancellationRequested();

        if (!downloadResult.Succeeded
            || downloadResult.Scenario is null
            || string.IsNullOrWhiteSpace(downloadResult.ArchivePath)
            || !Path.IsPathFullyQualified(downloadResult.ArchivePath))
        {
            return Failure(
                ModArchiveStagingStatus.InvalidDownload,
                "Нет успешного результата загрузки с абсолютным путём к архиву и проверенным сценарием; staging не выполнялся.");
        }

        var scenarioValidation = InstallScenarioParser.ValidateModel(downloadResult.Scenario);
        if (!scenarioValidation.Succeeded)
        {
            return Failure(
                ModArchiveStagingStatus.InvalidScenario,
                "Сценарий из результата загрузки недействителен; извлечение не выполнялось.",
                scenarioValidation.Issues
                    .Select(issue => new CompatibilityValidationIssue(issue.Path, issue.Message))
                    .ToList());
        }

        FileStream archiveStream;
        try
        {
            archiveStream = new FileStream(
                downloadResult.ArchivePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Failure(
                ModArchiveStagingStatus.StorageError,
                "Не удалось открыть временный архив для staging.");
        }

        await using (archiveStream.ConfigureAwait(false))
        {
            string computedSha256;
            try
            {
                computedSha256 = await ComputeSha256Async(archiveStream, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Failure(
                    ModArchiveStagingStatus.StorageError,
                    "Не удалось перечитать временный архив для повторной проверки SHA-256.");
            }

            var expectedSha256 = !string.IsNullOrWhiteSpace(downloadResult.ExpectedSha256)
                ? downloadResult.ExpectedSha256.Trim()
                : downloadResult.ComputedSha256?.Trim();
            if (string.IsNullOrWhiteSpace(expectedSha256)
                || expectedSha256.Length != 64
                || !expectedSha256.All(Uri.IsHexDigit))
            {
                return Failure(
                    ModArchiveStagingStatus.InvalidDownload,
                    "В результате загрузки отсутствует корректный SHA-256 архива; staging не выполнялся.");
            }

            if (!string.Equals(computedSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                return Failure(
                    ModArchiveStagingStatus.HashMismatch,
                    "SHA-256 архива не совпадает с ожидаемым или сохранённым хешем: архив изменился после загрузки.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            var inspection = await ZipArchiveFormatInspector
                .InspectAsync(archiveStream, cancellationToken)
                .ConfigureAwait(false);
            var inspectionFailure = MapInspectionFailure(inspection);
            if (inspectionFailure is not null)
            {
                return inspectionFailure;
            }

            cancellationToken.ThrowIfCancellationRequested();
            archiveStream.Position = 0;

            string? stagingDirectory = null;
            var keepStagingDirectory = false;
            try
            {
                using var archive = new ZipArchive(
                    archiveStream,
                    ZipArchiveMode.Read,
                    leaveOpen: true,
                    entryNameEncoding: ZipArchiveEncoding.EntryNameEncoding);
                var entryFailure = ValidateArchiveEntries(archive, cancellationToken, out var regularFiles);
                if (entryFailure is not null)
                {
                    return entryFailure;
                }

                var actions = downloadResult.Scenario.Actions;
                var pending = new List<PendingExtraction>();
                for (var index = 0; index < actions.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var action = actions[index];
                    if (action.Operation != InstallScenarioOperation.CopyFile)
                    {
                        continue;
                    }

                    var sourcePath = action.SourcePath!;
                    if (!regularFiles.TryGetValue(sourcePath, out var entry))
                    {
                        return Failure(
                            ModArchiveStagingStatus.SourceNotFound,
                            $"В архиве не найдена ровно одна обычная запись для source \"{sourcePath}\" действия \"{action.ActionId}\".",
                            [new CompatibilityValidationIssue(
                                $"$.actions[{index}].source",
                                "Для source не найдена допустимая обычная запись центрального каталога ZIP.")]);
                    }

                    pending.Add(new PendingExtraction(
                        action.ActionId,
                        sourcePath,
                        action.TargetPath,
                        entry));
                }

                try
                {
                    var unsafeTemporaryRoot = FindReparsePointInExistingPath(_temporaryRoot);
                    if (unsafeTemporaryRoot is not null)
                    {
                        return Failure(
                            ModArchiveStagingStatus.StorageError,
                            BuildReparsePointFailureMessage(_temporaryRoot, unsafeTemporaryRoot));
                    }

                    Directory.CreateDirectory(_temporaryRoot);
                    if (!IsRegularDirectory(_temporaryRoot))
                    {
                        return Failure(
                            ModArchiveStagingStatus.StorageError,
                            BuildNotRegularDirectoryMessage(_temporaryRoot));
                    }

                    stagingDirectory = Path.Combine(_temporaryRoot, Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(stagingDirectory);
                    if (!IsRegularDirectory(stagingDirectory))
                    {
                        return Failure(
                            ModArchiveStagingStatus.StorageError,
                            BuildNotRegularDirectoryMessage(stagingDirectory));
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return Failure(
                        ModArchiveStagingStatus.StorageError,
                        "Не удалось создать уникальную временную staging-папку.");
                }

                var stagingRootFull = Path.GetFullPath(stagingDirectory);
                var extracted = new List<StagedArchiveFile>();
                var stagedByArchivePath = new Dictionary<string, StagedArtifact>(StringComparer.OrdinalIgnoreCase);
                long totalStagedBytes = 0;
                foreach (var item in pending)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (stagedByArchivePath.TryGetValue(item.Entry.NormalizedPath, out var alreadyStaged))
                    {
                        extracted.Add(new StagedArchiveFile(
                            item.ActionId,
                            item.SourcePath,
                            item.TargetPath,
                            alreadyStaged.RelativePath,
                            alreadyStaged.SizeBytes,
                            alreadyStaged.Sha256));
                        continue;
                    }

                    // Revalidate the relative path immediately before creating directories/writing.
                    if (!InstallScenarioPathRules.TryValidateRelativePath(
                            item.Entry.NormalizedPath,
                            out var validatedRelative,
                            out _)
                        || !string.Equals(validatedRelative, item.Entry.NormalizedPath, StringComparison.Ordinal))
                    {
                        return Failure(
                            ModArchiveStagingStatus.UnsafeArchivePath,
                            $"Путь записи архива \"{item.Entry.NormalizedPath}\" не прошёл повторную проверку перед записью.");
                    }

                    var destinationPath = Path.GetFullPath(Path.Combine(
                        stagingRootFull,
                        validatedRelative.Replace('/', Path.DirectorySeparatorChar)));
                    if (!IsStrictlyBelowRoot(stagingRootFull, destinationPath))
                    {
                        return Failure(
                            ModArchiveStagingStatus.UnsafeArchivePath,
                            "Путь извлечения выходит за пределы staging-папки.");
                    }

                    var parentFailure = EnsureParentDirectories(stagingRootFull, destinationPath);
                    if (parentFailure is not null)
                    {
                        return parentFailure;
                    }

                    if (File.Exists(destinationPath) || Directory.Exists(destinationPath))
                    {
                        return Failure(
                            ModArchiveStagingStatus.PathConflict,
                            $"Путь извлечения \"{validatedRelative}\" уже занят файлом или папкой в staging.");
                    }

                    var declaredLength = item.Entry.Entry.Length;
                    if (declaredLength < 0)
                    {
                        return Failure(
                            ModArchiveStagingStatus.ArchiveCorrupted,
                            "ZIP-запись имеет некорректный объявленный размер.");
                    }

                    if (declaredLength > _maxExtractedBytes - totalStagedBytes)
                    {
                        return Failure(
                            ModArchiveStagingStatus.ExtractionTooLarge,
                            $"Суммарный размер извлекаемых файлов превышает допустимый предел {_maxExtractedBytes} байт.");
                    }

                    var extraction = await ExtractEntryAsync(
                            item.Entry.Entry,
                            destinationPath,
                            _maxExtractedBytes - totalStagedBytes,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (extraction.FailureStatus is not null)
                    {
                        return Failure(
                            extraction.FailureStatus.Value,
                            extraction.Message ?? "Не удалось безопасно извлечь файл из архива.");
                    }

                    totalStagedBytes += extraction.BytesWritten;
                    var artifact = new StagedArtifact(
                        validatedRelative,
                        extraction.BytesWritten,
                        extraction.Sha256!);
                    stagedByArchivePath.Add(item.Entry.NormalizedPath, artifact);
                    extracted.Add(new StagedArchiveFile(
                        item.ActionId,
                        item.SourcePath,
                        item.TargetPath,
                        artifact.RelativePath,
                        artifact.SizeBytes,
                        artifact.Sha256));
                }

                cancellationToken.ThrowIfCancellationRequested();
                keepStagingDirectory = true;
                var message = extracted.Count == 0
                    ? "В сценарии нет действий copy_file; создана пустая временная staging-папка, игровые файлы не изменялись."
                    : $"Файлы сценария ({extracted.Count}) безопасно извлечены во временную staging-папку; игровые файлы не изменялись.";
                return new ModArchiveStagingResult(
                    ModArchiveStagingStatus.Succeeded,
                    stagingDirectory,
                    extracted.AsReadOnly(),
                    message,
                    [],
                    computedSha256,
                    downloadResult.Scenario.ScenarioId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Failure(
                    ModArchiveStagingStatus.ArchiveCorrupted,
                    "Архив ZIP повреждён или не может быть безопасно прочитан.");
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentOutOfRangeException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Failure(
                    ModArchiveStagingStatus.StorageError,
                    "Не удалось записать или прочитать файлы во временной staging-папке.");
            }
            finally
            {
                if (!keepStagingDirectory && stagingDirectory is not null)
                {
                    TryDeleteDirectory(stagingDirectory);
                }
            }
        }
    }

    private static async Task<string> ComputeSha256Async(
        FileStream stream,
        CancellationToken cancellationToken)
    {
        stream.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytesRead = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                break;
            }

            hash.AppendData(buffer, 0, bytesRead);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static ModArchiveStagingResult? MapInspectionFailure(ZipArchiveInspectionResult result)
    {
        return result switch
        {
            ZipArchiveInspectionResult.Valid => null,
            ZipArchiveInspectionResult.UnsupportedFormat => Failure(
                ModArchiveStagingStatus.ArchiveFormatUnsupported,
                "Формат архива не поддерживается: ожидается однодисковый незашифрованный стандартный ZIP (Store/Deflate)."),
            ZipArchiveInspectionResult.Corrupted => Failure(
                ModArchiveStagingStatus.ArchiveCorrupted,
                "Архив ZIP повреждён или не может быть прочитан."),
            ZipArchiveInspectionResult.TooManyEntries => Failure(
                ModArchiveStagingStatus.ArchiveTooManyEntries,
                $"В архиве слишком много записей: допускается не более {ModArchiveContract.MaxArchiveEntries}, каталог ZIP не более {ModArchiveContract.MaxCentralDirectoryBytes} байт."),
            ZipArchiveInspectionResult.UncompressedLimitExceeded => Failure(
                ModArchiveStagingStatus.ArchiveUncompressedTooLarge,
                $"Суммарный распакованный размер архива превышает допустимый предел проверки {ModArchiveContract.MaxUncompressedValidationBytes} байт."),
            ZipArchiveInspectionResult.StorageError => Failure(
                ModArchiveStagingStatus.StorageError,
                "Не удалось повторно прочитать временный архив для проверки."),
            _ => Failure(
                ModArchiveStagingStatus.ArchiveCorrupted,
                "Архив ZIP повреждён или не может быть прочитан.")
        };
    }

    private static ModArchiveStagingResult? ValidateArchiveEntries(
        ZipArchive archive,
        CancellationToken cancellationToken,
        out Dictionary<string, ValidatedArchiveEntry> regularFiles)
    {
        regularFiles = new Dictionary<string, ValidatedArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        var entries = archive.Entries;
        if (entries.Count > ModArchiveContract.MaxArchiveEntries)
        {
            return Failure(
                ModArchiveStagingStatus.ArchiveTooManyEntries,
                $"В архиве слишком много записей: допускается не более {ModArchiveContract.MaxArchiveEntries}.");
        }

        var allPaths = new Dictionary<string, ArchivePathKind>(StringComparer.OrdinalIgnoreCase);
        var directoryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.IsEncrypted)
            {
                return Failure(
                    ModArchiveStagingStatus.ArchiveFormatUnsupported,
                    "Зашифрованные записи ZIP не поддерживаются.");
            }

            var rawName = entry.FullName;
            if (string.IsNullOrEmpty(rawName))
            {
                return Failure(
                    ModArchiveStagingStatus.UnsafeArchivePath,
                    "ZIP содержит запись с пустым именем.");
            }

            var attributes = unchecked((uint)entry.ExternalAttributes);
            var unixFileType = (attributes >> 16) & 0xF000u;
            var dosAttributes = attributes & 0xFFFFu;
            if (unixFileType is not (0u or 0x8000u or 0x4000u) || (dosAttributes & 0x400u) != 0)
            {
                return Failure(
                    ModArchiveStagingStatus.UnsupportedFileType,
                    $"Запись архива \"{rawName}\" является символической ссылкой или специальным файлом.");
            }

            var isDirectory = rawName.EndsWith('/')
                || unixFileType == 0x4000u
                || (dosAttributes & 0x10u) != 0;
            var pathCandidate = isDirectory && rawName.EndsWith('/') ? rawName[..^1] : rawName;
            if (!InstallScenarioPathRules.TryValidateRelativePath(pathCandidate, out var normalizedPath, out var error))
            {
                return Failure(
                    ModArchiveStagingStatus.UnsafeArchivePath,
                    $"Недопустимый путь записи архива \"{rawName}\": {error}");
            }

            if (isDirectory)
            {
                // Some packers emit a non-empty empty-Deflate stream (compressed length 2) for
                // directory entries; only the uncompressed size must be zero.
                if (entry.Length != 0)
                {
                    return Failure(
                        ModArchiveStagingStatus.ArchiveCorrupted,
                        $"Запись папки \"{rawName}\" содержит данные.");
                }
            }
            else if (entry.Length < 0)
            {
                return Failure(
                    ModArchiveStagingStatus.ArchiveCorrupted,
                    $"Запись архива \"{rawName}\" имеет некорректный размер.");
            }

            var kind = isDirectory ? ArchivePathKind.Directory : ArchivePathKind.File;
            if (allPaths.TryGetValue(normalizedPath, out var existingKind))
            {
                return existingKind == kind
                    ? Failure(
                        ModArchiveStagingStatus.DuplicateArchivePath,
                        $"В архиве повторяется путь \"{normalizedPath}\" (без учёта регистра).")
                    : Failure(
                        ModArchiveStagingStatus.PathConflict,
                        $"Путь \"{normalizedPath}\" одновременно используется как файл и папка.");
            }

            var segments = normalizedPath.Split('/');
            var prefix = string.Empty;
            for (var segmentIndex = 0; segmentIndex < segments.Length - 1; segmentIndex++)
            {
                prefix = segmentIndex == 0 ? segments[segmentIndex] : prefix + "/" + segments[segmentIndex];
                if (allPaths.TryGetValue(prefix, out var ancestorKind) && ancestorKind == ArchivePathKind.File)
                {
                    return Failure(
                        ModArchiveStagingStatus.PathConflict,
                        $"Путь \"{normalizedPath}\" конфликтует с файлом \"{prefix}\": файл и папка не могут иметь один и тот же путь.");
                }

                directoryPaths.Add(prefix);
            }

            if (kind == ArchivePathKind.File && directoryPaths.Contains(normalizedPath))
            {
                return Failure(
                    ModArchiveStagingStatus.PathConflict,
                    $"Файл \"{normalizedPath}\" конфликтует с папкой с тем же путём.");
            }

            if (kind == ArchivePathKind.Directory)
            {
                directoryPaths.Add(normalizedPath);
            }

            allPaths.Add(normalizedPath, kind);
            if (kind == ArchivePathKind.File)
            {
                regularFiles.Add(normalizedPath, new ValidatedArchiveEntry(entry, normalizedPath));
            }
        }

        return null;
    }

    private async Task<EntryExtractionOutcome> ExtractEntryAsync(
        ZipArchiveEntry entry,
        string destinationPath,
        long remainingBytes,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var entryStream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
            Stream outputStream;
            try
            {
                outputStream = _createStagingFile(destinationPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
            {
                return EntryExtractionOutcome.Failed(
                    ModArchiveStagingStatus.StorageError,
                    "Не удалось создать файл во временной staging-папке.");
            }

            await using (outputStream.ConfigureAwait(false))
            {
                using var fileHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[BufferSize];
                uint crc = 0xFFFFFFFF;
                long writtenBytes = 0;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int bytesRead;
                    try
                    {
                        bytesRead = await entryStream
                            .ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
                    {
                        return EntryExtractionOutcome.Failed(
                            ModArchiveStagingStatus.ArchiveCorrupted,
                            "Не удалось распаковать запись ZIP: данные повреждены или формат не поддерживается.");
                    }
                    catch (IOException)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        return EntryExtractionOutcome.Failed(
                            ModArchiveStagingStatus.ArchiveCorrupted,
                            "Ошибка чтения записи ZIP.");
                    }

                    if (bytesRead == 0)
                    {
                        break;
                    }

                    if (writtenBytes > entry.Length - bytesRead)
                    {
                        return EntryExtractionOutcome.Failed(
                            ModArchiveStagingStatus.ArchiveCorrupted,
                            "Фактический размер записи ZIP превышает объявленный.");
                    }

                    if (writtenBytes > remainingBytes - bytesRead)
                    {
                        return EntryExtractionOutcome.Failed(
                            ModArchiveStagingStatus.ExtractionTooLarge,
                            "Суммарный размер извлекаемых файлов превышает допустимый предел.");
                    }

                    writtenBytes += bytesRead;
                    crc = ZipCrc32.Update(crc, buffer.AsSpan(0, bytesRead));
                    fileHash.AppendData(buffer, 0, bytesRead);
                    try
                    {
                        await outputStream
                            .WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        return EntryExtractionOutcome.Failed(
                            ModArchiveStagingStatus.StorageError,
                            "Не удалось записать файл во временную staging-папку.");
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                }

                crc ^= 0xFFFFFFFF;
                if (writtenBytes != entry.Length || crc != entry.Crc32)
                {
                    return EntryExtractionOutcome.Failed(
                        ModArchiveStagingStatus.ArchiveCorrupted,
                        "Размер или CRC-32 записи ZIP не совпадает с центральным каталогом.");
                }

                try
                {
                    await outputStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return EntryExtractionOutcome.Failed(
                        ModArchiveStagingStatus.StorageError,
                        "Не удалось сохранить файл во временной staging-папке.");
                }

                var sha256 = Convert.ToHexString(fileHash.GetHashAndReset()).ToLowerInvariant();
                return EntryExtractionOutcome.Succeeded(writtenBytes, sha256);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            return EntryExtractionOutcome.Failed(
                ModArchiveStagingStatus.ArchiveCorrupted,
                "Не удалось открыть запись ZIP: данные повреждены или формат не поддерживается.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return EntryExtractionOutcome.Failed(
                ModArchiveStagingStatus.StorageError,
                "Не удалось записать или прочитать файл во временной staging-папке.");
        }
    }

    private static ModArchiveStagingResult? EnsureParentDirectories(
        string stagingRootFull,
        string destinationPath)
    {
        var rootAttributes = File.GetAttributes(stagingRootFull);
        if ((rootAttributes & FileAttributes.ReparsePoint) != 0 || (rootAttributes & FileAttributes.Directory) == 0)
        {
            return Failure(
                ModArchiveStagingStatus.UnsafeArchivePath,
                "Корень staging-папки не является обычной папкой.");
        }

        var parentPath = Path.GetDirectoryName(destinationPath);
        if (string.IsNullOrEmpty(parentPath) || !IsWithinRoot(stagingRootFull, parentPath))
        {
            return Failure(
                ModArchiveStagingStatus.UnsafeArchivePath,
                "Путь извлечения выходит за пределы staging-папки.");
        }

        var relativeParent = Path.GetRelativePath(stagingRootFull, parentPath);
        if (relativeParent == ".")
        {
            return null;
        }

        var current = stagingRootFull;
        foreach (var segment in relativeParent.Split(
                     Path.DirectorySeparatorChar,
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (File.Exists(current))
            {
                return Failure(
                    ModArchiveStagingStatus.PathConflict,
                    "Родительский путь извлечения занят файлом.");
            }

            if (Directory.Exists(current))
            {
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return Failure(
                        ModArchiveStagingStatus.UnsafeArchivePath,
                        "Компонент пути staging является ссылкой или точкой повторной обработки.");
                }
            }
            else
            {
                Directory.CreateDirectory(current);
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return Failure(
                        ModArchiveStagingStatus.UnsafeArchivePath,
                        "Созданный компонент пути staging является точкой повторной обработки.");
                }
            }
        }

        return null;
    }

    private static bool IsWithinRoot(string rootFull, string pathFull)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(pathFull, rootFull, comparison))
        {
            return true;
        }

        var rootWithSeparator = Path.EndsInDirectorySeparator(rootFull)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;
        return pathFull.StartsWith(rootWithSeparator, comparison);
    }

    private static bool IsStrictlyBelowRoot(string rootFull, string pathFull)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return !string.Equals(pathFull, rootFull, comparison)
            && IsWithinRoot(rootFull, pathFull);
    }

    private static string? FindReparsePointInExistingPath(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
        {
            return null;
        }

        var current = root;
        if (Directory.Exists(current)
            && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
        {
            return current;
        }

        var remainder = fullPath.Length > root.Length ? fullPath[root.Length..] : string.Empty;
        foreach (var segment in remainder.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!Directory.Exists(current))
            {
                break;
            }

            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                return current;
            }
        }

        return null;
    }

    private static bool IsRegularDirectory(string path)
    {
        var attributes = File.GetAttributes(path);
        return (attributes & FileAttributes.Directory) != 0
            && (attributes & FileAttributes.ReparsePoint) == 0;
    }

    private static string BuildReparsePointFailureMessage(string temporaryPath, string? reparsePoint)
    {
        var componentText = string.IsNullOrEmpty(reparsePoint)
            || string.Equals(reparsePoint, temporaryPath, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : $" (компонент \"{reparsePoint}\")";
        return $"Staging не может работать: путь \"{temporaryPath}\"{componentText} содержит junction или точку повторной обработки (символическую ссылку). Выберите другой временный каталог вне ссылок и повторите.";
    }

    private static string BuildNotRegularDirectoryMessage(string path)
    {
        return $"Staging не может работать: путь \"{path}\" не является обычной папкой (это файл, ссылка или точка повторной обработки). Выберите другой временный каталог и повторите.";
    }

    private static ModArchiveStagingResult Failure(
        ModArchiveStagingStatus status,
        string message,
        IReadOnlyList<CompatibilityValidationIssue>? issues = null)
    {
        return new ModArchiveStagingResult(
            status,
            null,
            [],
            message,
            issues ?? []);
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of the isolated temporary staging directory.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of the isolated temporary staging directory.
        }
    }

    private enum ArchivePathKind
    {
        File,
        Directory
    }

    private sealed record ValidatedArchiveEntry(ZipArchiveEntry Entry, string NormalizedPath);

    private sealed record PendingExtraction(
        string ActionId,
        string SourcePath,
        string TargetPath,
        ValidatedArchiveEntry Entry);

    private sealed record StagedArtifact(string RelativePath, long SizeBytes, string Sha256);

    private sealed record EntryExtractionOutcome(
        ModArchiveStagingStatus? FailureStatus,
        string? Message,
        long BytesWritten,
        string? Sha256)
    {
        public static EntryExtractionOutcome Succeeded(long bytesWritten, string sha256)
        {
            return new EntryExtractionOutcome(null, null, bytesWritten, sha256);
        }

        public static EntryExtractionOutcome Failed(ModArchiveStagingStatus status, string message)
        {
            return new EntryExtractionOutcome(status, message, 0, null);
        }
    }
}

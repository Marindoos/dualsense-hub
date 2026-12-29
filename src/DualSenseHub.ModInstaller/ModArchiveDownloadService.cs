using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using DualSenseHub.Core.Validation;

namespace DualSenseHub.ModInstaller;

/// <summary>
/// Downloads a mod archive from the exact version's catalog DownloadUrl into a unique temporary
/// directory, enforces the configured streaming size limit, verifies the optional SHA-256 and
/// unencrypted standard ZIP integrity (sizes and CRC-32), and removes temporary files on any failure
/// or cancellation. On success the caller owns the temporary directory and archive.
/// It never uses the mod page SourceUrl as a download link, never reads a scenario from the archive,
/// and does not extract files into the game.
/// </summary>
public sealed class ModArchiveDownloadService : IModArchiveDownloadService
{
    internal const string UserAgent = "DualSenseHub-ModInstaller";

    private const int CopyBufferSize = 80 * 1024;
    private const int MaxRedirects = 5;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

    // One client for the application lifetime; the service does not own or dispose it.
    private static readonly Lazy<HttpClient> SharedHttpClient = new(CreateHttpClient);

    private readonly IInstallScenarioCatalog _scenarioCatalog;
    private readonly HttpClient _httpClient;
    private readonly string _temporaryRoot;
    private readonly long _maxDownloadBytes;

    private readonly TimeSpan _headerTimeout;
    private readonly TimeSpan _idleTimeout;
    private readonly Func<string, Stream> _createTemporaryFile;

    public ModArchiveDownloadService(
        IInstallScenarioCatalog scenarioCatalog,
        ModArchiveDownloadOptions? options = null)
        : this(scenarioCatalog, SharedHttpClient.Value, options)
    {
    }

    // Internal on purpose: an arbitrary client could follow redirects or reach private addresses.
    internal ModArchiveDownloadService(
        IInstallScenarioCatalog scenarioCatalog,
        HttpClient httpClient,
        ModArchiveDownloadOptions? options = null,
        Func<string, Stream>? createTemporaryFile = null)
    {
        _scenarioCatalog = scenarioCatalog ?? throw new ArgumentNullException(nameof(scenarioCatalog));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

        var effectiveOptions = options ?? new ModArchiveDownloadOptions();
        if (string.IsNullOrWhiteSpace(effectiveOptions.TemporaryRoot)
            || !Path.IsPathFullyQualified(effectiveOptions.TemporaryRoot))
        {
            throw new ArgumentException(
                "Временный каталог загрузки должен быть абсолютным путём.",
                nameof(options));
        }

        if (effectiveOptions.MaxDownloadBytes <= 0
            || effectiveOptions.MaxDownloadBytes > ModArchiveContract.MaxDownloadBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"Лимит загрузки должен быть положительным и не превышать {ModArchiveContract.MaxDownloadBytes} байт.");
        }

        if (effectiveOptions.HeaderTimeout <= TimeSpan.Zero || effectiveOptions.IdleTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Таймауты загрузки должны быть положительными.");
        }

        _headerTimeout = effectiveOptions.HeaderTimeout;
        _idleTimeout = effectiveOptions.IdleTimeout;
        _createTemporaryFile = createTemporaryFile ?? CreateTemporaryFile;
        _temporaryRoot = Path.GetFullPath(effectiveOptions.TemporaryRoot);
        _maxDownloadBytes = effectiveOptions.MaxDownloadBytes;
    }

    /// <summary>
    /// Creates the production HTTP client. Automatic redirects and the system proxy are disabled so that
    /// every hop is validated before it is requested and the connected IP address is the checked one.
    /// </summary>
    internal static HttpClient CreateHttpClient()
    {
        return new HttpClient(CreateHandler(), disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    internal static SocketsHttpHandler CreateHandler()
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = ConnectTimeout,
            ConnectCallback = ConnectToPublicAddressAsync
        };
    }

    private static async ValueTask<Stream> ConnectToPublicAddressAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var addresses = await Dns
            .GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken)
            .ConfigureAwait(false);
        if (addresses.Length == 0 || !addresses.All(DownloadAddressPolicy.IsPublicAddress))
        {
            throw new HttpRequestException("Адрес сервера загрузки не является публичным.");
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket
                .ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken)
                .ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static Stream CreateTemporaryFile(string path)
    {
        return new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            CopyBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    /// <summary>Sends the GET request, validating every redirect target before it is requested.</summary>
    private async Task<(HttpResponseMessage? Response, DownloadAttempt? Failure)> SendWithCheckedRedirectsAsync(
        Uri uri,
        CancellationToken cancellationToken)
    {
        for (var redirects = 0; ; redirects++)
        {
            if (!DownloadAddressPolicy.IsAllowedUri(uri))
            {
                return (null, DownloadFailure(
                    ModArchiveDownloadStatus.Unsupported,
                    "Загрузка разрешена только по HTTPS с публичных адресов (включая каждое перенаправление)."));
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/zip"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.1));
            request.Headers.UserAgent.ParseAdd(UserAgent);

            using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            headerTimeout.CancelAfter(_headerTimeout);
            var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token)
                .ConfigureAwait(false);

            if (response.StatusCode is not (HttpStatusCode.MovedPermanently
                or HttpStatusCode.Found
                or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect))
            {
                return (response, null);
            }

            var location = response.Headers.Location;
            response.Dispose();
            if (location is null || redirects >= MaxRedirects || !Uri.TryCreate(uri, location, out var next))
            {
                return (null, DownloadFailure(
                    ModArchiveDownloadStatus.HttpError,
                    "Недопустимое перенаправление загрузки или превышено число перенаправлений."));
            }

            uri = next;
        }
    }

    public async Task<ModArchiveDownloadResult> DownloadAndValidateAsync(
        string modId,
        string modVersion,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var target = await _scenarioCatalog
            .GetInstallTargetAsync(modId, modVersion, cancellationToken)
            .ConfigureAwait(false);

        if (target.Status == InstallScenarioLookupStatus.NotFound)
        {
            return Failure(
                ModArchiveDownloadStatus.NotFound,
                "Сценарий установки для указанной модификации и версии не найден в локальном каталоге; загрузка не выполнялась.");
        }

        if (target.Status != InstallScenarioLookupStatus.Found
            || target.Scenario is null
            || target.TrustStatus is null)
        {
            return Failure(
                ModArchiveDownloadStatus.InvalidCatalog,
                "Сценарий установки или метаданные выбранной версии в локальном каталоге недействительны; загрузка не выполнялась.",
                issues: target.Issues);
        }

        var scenario = target.Scenario;
        var trustStatus = target.TrustStatus.Value;

        if (string.IsNullOrWhiteSpace(target.DownloadUrl))
        {
            return Failure(
                ModArchiveDownloadStatus.Unsupported,
                "Для выбранной версии модификации не указан DownloadUrl; загрузка не выполнялась (SourceUrl страницы мода не используется как ссылка на архив).",
                trustStatus,
                scenario: scenario);
        }

        if (!CompatibilityUrl.TryValidateHttpUrl(target.DownloadUrl, out _, out var downloadUri)
            || downloadUri is null)
        {
            return Failure(
                ModArchiveDownloadStatus.Unsupported,
                "DownloadUrl выбранной версии не является допустимой HTTP/HTTPS-ссылкой; загрузка не выполнялась.",
                trustStatus,
                scenario: scenario);
        }

        string? expectedSha256 = null;
        if (!string.IsNullOrWhiteSpace(target.ExpectedSha256))
        {
            var trimmedHash = target.ExpectedSha256.Trim();
            if (trimmedHash.Length != 64 || !trimmedHash.All(Uri.IsHexDigit))
            {
                return new ModArchiveDownloadResult(
                    ModArchiveDownloadStatus.InvalidCatalog,
                    null,
                    null,
                    0,
                    null,
                    target.ExpectedSha256,
                    false,
                    trustStatus,
                    scenario,
                    "Ожидаемый SHA-256 в локальном каталоге имеет некорректный формат; загрузка не выполнялась.",
                    [
                        new CompatibilityValidationIssue(
                            "$.expected_sha256",
                            "Ожидаемый SHA-256 должен состоять из 64 шестнадцатеричных символов.")
                    ]);
            }

            expectedSha256 = trimmedHash.ToLowerInvariant();
        }

        var attempt = await DownloadToTemporaryFileAsync(downloadUri, cancellationToken).ConfigureAwait(false);
        if (attempt.Status != ModArchiveDownloadStatus.Succeeded)
        {
            return new ModArchiveDownloadResult(
                attempt.Status,
                null,
                null,
                attempt.DownloadedBytes,
                attempt.ComputedSha256,
                expectedSha256,
                false,
                trustStatus,
                scenario,
                attempt.Message,
                []);
        }

        var temporaryDirectory = attempt.TemporaryDirectoryPath!;
        var archivePath = attempt.ArchivePath!;
        var keepTemporaryFiles = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var hashVerified = expectedSha256 is not null;
            if (expectedSha256 is not null
                && !string.Equals(attempt.ComputedSha256, expectedSha256, StringComparison.Ordinal))
            {
                return Failure(
                    ModArchiveDownloadStatus.HashMismatch,
                    "SHA-256 загруженного архива не совпадает с ожидаемым значением.",
                    trustStatus,
                    expectedSha256,
                    scenario,
                    attempt.DownloadedBytes,
                    attempt.ComputedSha256);
            }

            var inspection = await ZipArchiveFormatInspector
                .InspectAsync(archivePath, cancellationToken)
                .ConfigureAwait(false);
            if (inspection == ZipArchiveInspectionResult.UnsupportedFormat)
            {
                return Failure(
                    ModArchiveDownloadStatus.ArchiveFormatUnsupported,
                    "Формат архива не поддерживается: ожидается незашифрованный стандартный ZIP-архив (Store/Deflate).",
                    trustStatus,
                    expectedSha256,
                    scenario,
                    attempt.DownloadedBytes,
                    attempt.ComputedSha256,
                    hashVerified);
            }

            if (inspection == ZipArchiveInspectionResult.Corrupted)
            {
                return Failure(
                    ModArchiveDownloadStatus.ArchiveCorrupted,
                    "Архив ZIP повреждён или не может быть прочитан.",
                    trustStatus,
                    expectedSha256,
                    scenario,
                    attempt.DownloadedBytes,
                    attempt.ComputedSha256,
                    hashVerified);
            }

            if (inspection == ZipArchiveInspectionResult.TooManyEntries)
            {
                return Failure(
                    ModArchiveDownloadStatus.ArchiveTooManyEntries,
                    $"В архиве слишком много записей: допускается не более {ModArchiveContract.MaxArchiveEntries}, каталог ZIP не более {ModArchiveContract.MaxCentralDirectoryBytes} байт.",
                    trustStatus,
                    expectedSha256,
                    scenario,
                    attempt.DownloadedBytes,
                    attempt.ComputedSha256,
                    hashVerified);
            }

            if (inspection == ZipArchiveInspectionResult.UncompressedLimitExceeded)
            {
                return Failure(
                    ModArchiveDownloadStatus.ArchiveUncompressedTooLarge,
                    $"Суммарный распакованный размер архива превышает допустимый предел проверки {ModArchiveContract.MaxUncompressedValidationBytes} байт.",
                    trustStatus,
                    expectedSha256,
                    scenario,
                    attempt.DownloadedBytes,
                    attempt.ComputedSha256,
                    hashVerified);
            }

            if (inspection == ZipArchiveInspectionResult.StorageError)
            {
                return Failure(
                    ModArchiveDownloadStatus.StorageError,
                    "Не удалось повторно прочитать временный архив для проверки.",
                    trustStatus,
                    expectedSha256,
                    scenario,
                    attempt.DownloadedBytes,
                    attempt.ComputedSha256,
                    hashVerified);
            }

            cancellationToken.ThrowIfCancellationRequested();
            keepTemporaryFiles = true;
            var message = hashVerified
                ? "Архив ZIP загружен и проверен; SHA-256 совпадает с ожидаемым значением."
                : "Архив ZIP загружен и проверен; ожидаемый SHA-256 не указан, поэтому целостность по хэшу не подтверждена.";
            return new ModArchiveDownloadResult(
                ModArchiveDownloadStatus.Succeeded,
                archivePath,
                temporaryDirectory,
                attempt.DownloadedBytes,
                attempt.ComputedSha256,
                expectedSha256,
                hashVerified,
                trustStatus,
                scenario,
                message,
                []);
        }
        finally
        {
            if (!keepTemporaryFiles)
            {
                TryDeleteDirectory(temporaryDirectory);
            }
        }
    }

    private async Task<DownloadAttempt> DownloadToTemporaryFileAsync(
        Uri downloadUri,
        CancellationToken cancellationToken)
    {
        string? temporaryDirectory = null;
        var keepTemporaryFiles = false;
        try
        {
            HttpResponseMessage? response;
            try
            {
                (response, var redirectFailure) = await SendWithCheckedRedirectsAsync(downloadUri, cancellationToken)
                    .ConfigureAwait(false);
                if (redirectFailure is not null)
                {
                    return redirectFailure;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return DownloadFailure(
                    ModArchiveDownloadStatus.NetworkError,
                    "Превышено время ожидания ответа сервера загрузки архива.");
            }
            catch (HttpRequestException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return DownloadFailure(
                    ModArchiveDownloadStatus.NetworkError,
                    "Не удалось подключиться к серверу загрузки архива.");
            }
            catch (IOException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return DownloadFailure(
                    ModArchiveDownloadStatus.NetworkError,
                    "Сетевая ошибка при получении ответа сервера загрузки архива.");
            }

            using (response!)
            {
                if (response!.StatusCode != HttpStatusCode.OK)
                {
                    return DownloadFailure(
                        ModArchiveDownloadStatus.HttpError,
                        $"Сервер загрузки вернул HTTP-код {(int)response.StatusCode}.");
                }

                if (response.Content.Headers.ContentLength is { } contentLength
                    && contentLength > _maxDownloadBytes)
                {
                    return DownloadFailure(
                        ModArchiveDownloadStatus.DownloadTooLarge,
                        $"Размер архива превышает лимит загрузки {_maxDownloadBytes} байт.");
                }

                try
                {
                    Directory.CreateDirectory(_temporaryRoot);
                    temporaryDirectory = Path.Combine(_temporaryRoot, Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(temporaryDirectory);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return DownloadFailure(
                        ModArchiveDownloadStatus.StorageError,
                        "Не удалось создать временный каталог для загрузки архива.");
                }

                var archivePath = Path.Combine(temporaryDirectory, "archive.zip");
                Stream contentStream;
                try
                {
                    contentStream = await response.Content
                        .ReadAsStreamAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    return DownloadFailure(
                        ModArchiveDownloadStatus.NetworkError,
                        "Чтение архива было прервано по таймауту.");
                }
                catch (HttpRequestException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return DownloadFailure(
                        ModArchiveDownloadStatus.NetworkError,
                        "Сетевая ошибка при открытии потока архива.");
                }
                catch (IOException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return DownloadFailure(
                        ModArchiveDownloadStatus.NetworkError,
                        "Сетевая ошибка при открытии потока архива.");
                }

                long totalBytes = 0;
                string computedSha256;
                try
                {
                    await using (contentStream.ConfigureAwait(false))
                    {
                        var fileStream = _createTemporaryFile(archivePath);
                        await using (fileStream.ConfigureAwait(false))
                        {
                            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                            using var idleTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                            var buffer = new byte[CopyBufferSize];
                            while (true)
                            {
                                int bytesRead;
                                try
                                {
                                    idleTimeout.CancelAfter(_idleTimeout);
                                    bytesRead = await contentStream
                                        .ReadAsync(buffer.AsMemory(0, buffer.Length), idleTimeout.Token)
                                        .ConfigureAwait(false);
                                    idleTimeout.CancelAfter(Timeout.InfiniteTimeSpan);
                                }
                                catch (Exception exception) when (exception is OperationCanceledException
                                    or HttpRequestException
                                    or IOException)
                                {
                                    cancellationToken.ThrowIfCancellationRequested();
                                    return DownloadFailure(
                                        ModArchiveDownloadStatus.NetworkError,
                                        "Сетевая ошибка или таймаут простоя при чтении архива.",
                                        totalBytes);
                                }

                                if (bytesRead == 0)
                                {
                                    break;
                                }

                                if (totalBytes > _maxDownloadBytes - bytesRead)
                                {
                                    return DownloadFailure(
                                        ModArchiveDownloadStatus.DownloadTooLarge,
                                        $"Размер архива превышает лимит загрузки {_maxDownloadBytes} байт.",
                                        totalBytes + bytesRead);
                                }

                                totalBytes += bytesRead;
                                await fileStream
                                    .WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken)
                                    .ConfigureAwait(false);
                                hash.AppendData(buffer, 0, bytesRead);
                            }

                            await fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                            computedSha256 = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                        }
                    }
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or ArgumentOutOfRangeException)
                {
                    // Covers creating, writing, flushing and closing the temporary file.
                    // ArgumentOutOfRangeException is how .NET reports "file too large" (EFBIG).
                    cancellationToken.ThrowIfCancellationRequested();
                    return DownloadFailure(
                        ModArchiveDownloadStatus.StorageError,
                        "Не удалось записать архив во временную папку.",
                        totalBytes);
                }

                cancellationToken.ThrowIfCancellationRequested();

                // Set only after the file is flushed and closed, so a late write error still cleans up.
                keepTemporaryFiles = true;
                return new DownloadAttempt(
                    ModArchiveDownloadStatus.Succeeded,
                    string.Empty,
                    temporaryDirectory,
                    archivePath,
                    totalBytes,
                    computedSha256);
            }
        }
        finally
        {
            if (!keepTemporaryFiles && temporaryDirectory is not null)
            {
                TryDeleteDirectory(temporaryDirectory);
            }
        }
    }

    private static ModArchiveDownloadResult Failure(
        ModArchiveDownloadStatus status,
        string message,
        CompatibilityTrustStatus? trustStatus = null,
        string? expectedSha256 = null,
        InstallScenario? scenario = null,
        long downloadedBytes = 0,
        string? computedSha256 = null,
        bool isSha256Verified = false,
        IReadOnlyList<CompatibilityValidationIssue>? issues = null)
    {
        return new ModArchiveDownloadResult(
            status,
            null,
            null,
            downloadedBytes,
            computedSha256,
            expectedSha256,
            isSha256Verified,
            trustStatus,
            scenario,
            message,
            issues ?? []);
    }

    private static DownloadAttempt DownloadFailure(
        ModArchiveDownloadStatus status,
        string message,
        long downloadedBytes = 0,
        string? computedSha256 = null)
    {
        return new DownloadAttempt(status, message, null, null, downloadedBytes, computedSha256);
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
            // Best-effort cleanup of the isolated temporary download directory.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of the isolated temporary download directory.
        }
    }

    private sealed record DownloadAttempt(
        ModArchiveDownloadStatus Status,
        string Message,
        string? TemporaryDirectoryPath,
        string? ArchivePath,
        long DownloadedBytes,
        string? ComputedSha256);
}

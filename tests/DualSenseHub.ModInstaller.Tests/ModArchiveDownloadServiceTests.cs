using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using DualSenseHub.ModInstaller;

namespace DualSenseHub.ModInstaller.Tests;

public sealed class ModArchiveDownloadServiceTests
{
    private const string DownloadUrl = "https://downloads.example.test/game-one-mod-1.2.0.zip";

    [Fact]
    public async Task DownloadAndValidateAsync_ValidZipWithMatchingSha256_SavesTemporaryArchive()
    {
        using var temporary = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var expectedSha256 = ComputeSha256(archiveBytes);
        var catalog = new StubScenarioCatalog(CreateFoundTarget(
            downloadUrl: DownloadUrl,
            expectedSha256: expectedSha256.ToUpperInvariant()));
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(archiveBytes, includeContentLength: false)));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.True(result.Succeeded);
        Assert.Equal(ModArchiveDownloadStatus.Succeeded, result.Status);
        Assert.Equal("game-one-mod", catalog.LastModId);
        Assert.Equal("1.2.0", catalog.LastModVersion);
        Assert.Equal(1, catalog.TargetCallCount);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal(new Uri(DownloadUrl), handler.LastRequestUri);
        Assert.Contains("application/zip", handler.LastAcceptHeaders);
        Assert.Equal(archiveBytes.Length, result.DownloadedBytes);
        Assert.Equal(expectedSha256, result.ComputedSha256);
        Assert.Equal(expectedSha256, result.ExpectedSha256);
        Assert.True(result.IsSha256Verified);
        Assert.Equal(CompatibilityTrustStatus.Known, result.TrustStatus);

        Assert.NotNull(result.ArchivePath);
        Assert.NotNull(result.Scenario);
        Assert.Equal("game-one-mod-1.2.0", result.Scenario.ScenarioId);
        Assert.Equal("game-one-mod", result.Scenario.ModId);
        Assert.Equal("1.2.0", result.Scenario.ModVersion);
        Assert.Equal(InstallScenarioOperation.CopyFile, Assert.Single(result.Scenario.Actions).Operation);
        Assert.NotNull(result.TemporaryDirectoryPath);
        Assert.StartsWith(
            Path.GetFullPath(temporary.Path),
            Path.GetFullPath(result.TemporaryDirectoryPath),
            StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(result.ArchivePath));
        Assert.Equal(archiveBytes, await File.ReadAllBytesAsync(result.ArchivePath!));
        Assert.Empty(result.Issues);
        Assert.Contains("SHA-256", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_UnknownSha256_ReportsUnverifiedHashWithoutClaimingSafety()
    {
        using var temporary = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive("payload/scenario.json", "{}");
        var expectedSha256 = ComputeSha256(archiveBytes);
        var catalog = new StubScenarioCatalog(CreateFoundTarget(expectedSha256: null));
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(archiveBytes)));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.True(result.Succeeded);
        Assert.False(result.IsSha256Verified);
        Assert.Null(result.ExpectedSha256);
        Assert.Equal(expectedSha256, result.ComputedSha256);
        Assert.Contains("не указан", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("не подтверждена", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(result.ArchivePath);
        Assert.True(File.Exists(result.ArchivePath));
    }

    [Fact]
    public async Task DownloadAndValidateAsync_WrongSha256_ReturnsHashMismatchAndCleansTempFiles()
    {
        using var temporary = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var actualSha256 = ComputeSha256(archiveBytes);
        var wrongSha256 = new string('0', 64);
        Assert.NotEqual(wrongSha256, actualSha256);
        var catalog = new StubScenarioCatalog(CreateFoundTarget(expectedSha256: wrongSha256));
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(archiveBytes)));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.HashMismatch, result.Status);
        Assert.False(result.Succeeded);
        Assert.False(result.IsSha256Verified);
        Assert.Null(result.ArchivePath);
        Assert.Null(result.TemporaryDirectoryPath);
        Assert.Equal(archiveBytes.Length, result.DownloadedBytes);
        Assert.Equal(actualSha256, result.ComputedSha256);
        Assert.Equal(wrongSha256, result.ExpectedSha256);
        Assert.Equal(CompatibilityTrustStatus.Known, result.TrustStatus);
        Assert.NotNull(result.Scenario);
        Assert.Contains("SHA-256", result.Message, StringComparison.OrdinalIgnoreCase);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_MalformedExpectedSha256_RejectsCatalogBeforeDownload()
    {
        using var temporary = new TemporaryDirectory();
        var catalog = new StubScenarioCatalog(CreateFoundTarget(expectedSha256: "not-a-sha256"));
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP must not be called."));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.InvalidCatalog, result.Status);
        Assert.False(result.IsSha256Verified);
        Assert.Equal(0, handler.CallCount);
        Assert.Contains(result.Issues, issue => issue.Path == "$.expected_sha256");
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_MissingDownloadUrl_ReturnsUnsupportedWithoutUsingSourceUrl()
    {
        using var temporary = new TemporaryDirectory();
        var catalog = new StubScenarioCatalog(CreateFoundTarget(downloadUrl: null));
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP must not be called."));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.Unsupported, result.Status);
        Assert.Null(result.ArchivePath);
        Assert.NotNull(result.Scenario);
        Assert.Equal(CompatibilityTrustStatus.Known, result.TrustStatus);
        Assert.Contains("DownloadUrl", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SourceUrl", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, handler.CallCount);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Theory]
    [InlineData("ftp://downloads.example.test/archive.zip")]
    [InlineData("file:///C:/archive.zip")]
    [InlineData("https://user:password@downloads.example.test/archive.zip")]
    [InlineData("https://downloads.example.test/archive\n.zip")]
    [InlineData("not a url")]
    public async Task DownloadAndValidateAsync_InvalidDownloadUrl_ReturnsUnsupportedWithoutDownload(
        string downloadUrl)
    {
        using var temporary = new TemporaryDirectory();
        var catalog = new StubScenarioCatalog(CreateFoundTarget(downloadUrl: downloadUrl));
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP must not be called."));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.Unsupported, result.Status);
        Assert.Equal(0, handler.CallCount);
        Assert.Null(result.ArchivePath);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_NotFoundOrInvalidCatalog_DoesNotDownload()
    {
        using var temporary = new TemporaryDirectory();
        var notFoundCatalog = new StubScenarioCatalog(new InstallTargetLookupResult(
            InstallScenarioLookupStatus.NotFound,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            []));
        var invalidIssues = new[]
        {
            new CompatibilityValidationIssue("$.actions[0].operation", "Недопустимая операция.")
        };
        var invalidCatalog = new StubScenarioCatalog(new InstallTargetLookupResult(
            InstallScenarioLookupStatus.Invalid,
            "game-one-mod",
            "1.2.0",
            "Game One Mod",
            CompatibilityTrustStatus.Known,
            DownloadUrl,
            null,
            null,
            invalidIssues));
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP must not be called."));
        using var client = new HttpClient(handler);
        var options = new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path };

        var notFound = await new ModArchiveDownloadService(notFoundCatalog, client, options)
            .DownloadAndValidateAsync("game-one-mod", "1.2.0");
        var invalid = await new ModArchiveDownloadService(invalidCatalog, client, options)
            .DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.NotFound, notFound.Status);
        Assert.Null(notFound.Scenario);
        Assert.Equal(ModArchiveDownloadStatus.InvalidCatalog, invalid.Status);
        Assert.Null(invalid.Scenario);
        Assert.Equal(invalidIssues, invalid.Issues);
        Assert.Equal(0, handler.CallCount);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_UnsupportedArchiveFormat_RejectsAndCleansTempFiles()
    {
        using var temporary = new TemporaryDirectory();
        var notZip = Encoding.UTF8.GetBytes("this is not a zip archive");
        var catalog = new StubScenarioCatalog(CreateFoundTarget(expectedSha256: ComputeSha256(notZip)));
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(notZip)));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.ArchiveFormatUnsupported, result.Status);
        Assert.False(result.Succeeded);
        Assert.True(result.IsSha256Verified);
        Assert.Null(result.ArchivePath);
        Assert.Contains("ZIP", result.Message, StringComparison.OrdinalIgnoreCase);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_TruncatedZip_RejectsAsCorruptedAndCleansTempFiles()
    {
        using var temporary = new TemporaryDirectory();
        var validArchive = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var truncated = validArchive[..^6];
        var catalog = new StubScenarioCatalog(CreateFoundTarget(expectedSha256: ComputeSha256(truncated)));
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(truncated)));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.ArchiveCorrupted, result.Status);
        Assert.False(result.Succeeded);
        Assert.Null(result.ArchivePath);
        Assert.Contains("поврежд", result.Message, StringComparison.OrdinalIgnoreCase);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_ZipWithBadEntryCrc_RejectsAsCorruptedAndCleansTempFiles()
    {
        using var temporary = new TemporaryDirectory();
        var validArchive = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var corrupted = CorruptCentralDirectoryCrc(validArchive);
        var catalog = new StubScenarioCatalog(CreateFoundTarget(expectedSha256: ComputeSha256(corrupted)));
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(corrupted)));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.ArchiveCorrupted, result.Status);
        Assert.True(result.IsSha256Verified);
        Assert.Null(result.ArchivePath);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_DeclaredUncompressedSizeTooLarge_RejectsAndCleansTempFiles()
    {
        using var temporary = new TemporaryDirectory();
        var validArchive = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var oversized = PatchCentralDirectoryUncompressedSize(
            validArchive,
            (uint)ModArchiveContract.MaxUncompressedValidationBytes + 1);
        var catalog = new StubScenarioCatalog(CreateFoundTarget());
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(oversized)));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.ArchiveUncompressedTooLarge, result.Status);
        Assert.Null(result.ArchivePath);
        Assert.Contains("распакованный", result.Message, StringComparison.OrdinalIgnoreCase);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_ContentLengthExceedsLimit_RejectsBeforeReadingBody()
    {
        using var temporary = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var body = new CountingStream(archiveBytes, chunkSize: 16);
        var catalog = new StubScenarioCatalog(CreateFoundTarget());
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(body, contentLength: archiveBytes.Length + 1)));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions
            {
                TemporaryRoot = temporary.Path,
                MaxDownloadBytes = archiveBytes.Length
            });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.DownloadTooLarge, result.Status);
        Assert.Equal(0, result.DownloadedBytes);
        Assert.Equal(0, body.TotalBytesRead);
        Assert.Null(result.ArchivePath);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_StreamingLimitExceeded_StopsDuringReadAndCleansTempFiles()
    {
        using var temporary = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive("payload/dinput8.dll", "library bytes");
        Assert.True(archiveBytes.Length > 100);
        var body = new CountingStream(archiveBytes, chunkSize: 64);
        var catalog = new StubScenarioCatalog(CreateFoundTarget());
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(body, includeContentLength: false)));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions
            {
                TemporaryRoot = temporary.Path,
                MaxDownloadBytes = 100
            });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.DownloadTooLarge, result.Status);
        Assert.InRange(result.DownloadedBytes, 101, 128);
        Assert.InRange(body.TotalBytesRead, 101, 128);
        Assert.True(body.TotalBytesRead < archiveBytes.Length);
        Assert.Null(result.ArchivePath);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_ExactDownloadLimit_IsAccepted()
    {
        using var temporary = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var body = new CountingStream(archiveBytes, chunkSize: 64);
        var catalog = new StubScenarioCatalog(CreateFoundTarget(expectedSha256: ComputeSha256(archiveBytes)));
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(body, includeContentLength: false)));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions
            {
                TemporaryRoot = temporary.Path,
                MaxDownloadBytes = archiveBytes.Length
            });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.True(result.Succeeded);
        Assert.Equal(archiveBytes.Length, result.DownloadedBytes);
        Assert.Equal(archiveBytes.Length, body.TotalBytesRead);
        Assert.NotNull(result.ArchivePath);
        Assert.True(File.Exists(result.ArchivePath));
    }

    [Fact]
    public async Task DownloadAndValidateAsync_NetworkError_ReturnsNetworkErrorAndCleansTempFiles()
    {
        using var temporary = new TemporaryDirectory();
        var catalog = new StubScenarioCatalog(CreateFoundTarget());
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new HttpRequestException("simulated network failure"));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.NetworkError, result.Status);
        Assert.Null(result.ArchivePath);
        Assert.Equal(CompatibilityTrustStatus.Known, result.TrustStatus);
        Assert.NotNull(result.Scenario);
        Assert.DoesNotContain("simulated network failure", result.Message, StringComparison.OrdinalIgnoreCase);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_ErrorStatusAndMidStreamIoFailure_ReturnErrorsAndCleanTempFiles()
    {
        using var temporary = new TemporaryDirectory();
        var catalog = new StubScenarioCatalog(CreateFoundTarget());
        var options = new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path };

        var notFoundHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new ByteArrayContent([])
            }));
        using var notFoundClient = new HttpClient(notFoundHandler);
        var httpError = await new ModArchiveDownloadService(catalog, notFoundClient, options)
            .DownloadAndValidateAsync("game-one-mod", "1.2.0");
        Assert.Equal(ModArchiveDownloadStatus.HttpError, httpError.Status);
        Assert.Contains("404", httpError.Message, StringComparison.Ordinal);
        AssertNoTemporaryEntries(temporary.Path);

        var brokenBody = new FailingStream();
        var brokenHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(brokenBody, includeContentLength: false)));
        using var brokenClient = new HttpClient(brokenHandler);
        var networkError = await new ModArchiveDownloadService(catalog, brokenClient, options)
            .DownloadAndValidateAsync("game-one-mod", "1.2.0");
        Assert.Equal(ModArchiveDownloadStatus.NetworkError, networkError.Status);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_StorageError_DoesNotLeaveTemporaryFiles()
    {
        using var temporary = new TemporaryDirectory();
        var rootFile = temporary.WriteText("not-a-directory", "occupied");
        var archiveBytes = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var catalog = new StubScenarioCatalog(CreateFoundTarget());
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(archiveBytes)));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = rootFile });

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.StorageError, result.Status);
        Assert.Null(result.ArchivePath);
        Assert.Equal("occupied", await File.ReadAllTextAsync(rootFile));
    }

    [Fact]
    public async Task DownloadAndValidateAsync_PreCanceledToken_ThrowsWithoutCatalogOrHttpCall()
    {
        using var temporary = new TemporaryDirectory();
        var catalog = new StubScenarioCatalog(CreateFoundTarget());
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP must not be called."));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.DownloadAndValidateAsync("game-one-mod", "1.2.0", cancellation.Token));

        Assert.Equal(0, catalog.TargetCallCount);
        Assert.Equal(0, handler.CallCount);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_CancellationDuringStream_ThrowsAndCleansTemporaryFiles()
    {
        using var temporary = new TemporaryDirectory();
        var catalog = new StubScenarioCatalog(CreateFoundTarget());
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = new StallingStream(started);
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(body, includeContentLength: false)));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path });
        using var cancellation = new CancellationTokenSource();

        var downloadTask = service.DownloadAndValidateAsync(
            "game-one-mod",
            "1.2.0",
            cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => downloadTask);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public void Constructor_RejectsInvalidOptions()
    {
        using var temporary = new TemporaryDirectory();
        var catalog = new StubScenarioCatalog(CreateFoundTarget());
        using var client = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(CreateZipArchive("payload/file.bin", "x")))));

        Assert.Throws<ArgumentException>(() => new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = "relative\\path" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path, MaxDownloadBytes = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions
            {
                TemporaryRoot = temporary.Path,
                MaxDownloadBytes = ModArchiveContract.MaxDownloadBytes + 1
            }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions
            {
                TemporaryRoot = temporary.Path,
                HeaderTimeout = TimeSpan.Zero
            }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ModArchiveDownloadService(
            catalog,
            client,
            new ModArchiveDownloadOptions
            {
                TemporaryRoot = temporary.Path,
                IdleTimeout = TimeSpan.FromMilliseconds(-1)
            }));
    }

    [Theory]
    [InlineData("http://downloads.example.test/a.zip")]
    [InlineData("https://localhost/a.zip")]
    [InlineData("https://127.0.0.1/a.zip")]
    [InlineData("https://192.168.0.1/a.zip")]
    [InlineData("https://[::1]/a.zip")]
    [InlineData("https://[::ffff:10.0.0.1]/a.zip")]
    public async Task DownloadAndValidateAsync_DisallowedAddress_IsNeverRequested(string url)
    {
        using var temporary = new TemporaryDirectory();
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP must not be called."));
        using var client = new HttpClient(handler);
        var service = CreateService(temporary, client, url);

        var direct = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.Unsupported, direct.Status);
        Assert.Equal(0, handler.CallCount);

        var redirecting = new StubHttpMessageHandler((_, _) => Task.FromResult(CreateRedirect(url)));
        using var redirectingClient = new HttpClient(redirecting);
        var redirected = await CreateService(temporary, redirectingClient, DownloadUrl)
            .DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.Unsupported, redirected.Status);
        Assert.Equal(1, redirecting.CallCount);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_FollowsRelativeRedirectAndStopsAfterFive()
    {
        using var temporary = new TemporaryDirectory();
        var bytes = CreateZipArchive("a.txt", "x");
        var calls = 0;
        var once = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(calls++ == 0 ? CreateRedirect("/next.zip") : CreateResponse(bytes)));
        using var onceClient = new HttpClient(once);
        var ok = await CreateService(temporary, onceClient, DownloadUrl)
            .DownloadAndValidateAsync("game-one-mod", "1.2.0");
        Assert.True(ok.Succeeded);
        Assert.Equal(new Uri("https://downloads.example.test/next.zip"), once.LastRequestUri);

        var loop = new StubHttpMessageHandler((_, _) => Task.FromResult(CreateRedirect("/again.zip")));
        using var loopClient = new HttpClient(loop);
        var failed = await CreateService(temporary, loopClient, DownloadUrl)
            .DownloadAndValidateAsync("game-one-mod", "1.2.0");
        Assert.Equal(ModArchiveDownloadStatus.HttpError, failed.Status);
        Assert.Equal(6, loop.CallCount);
    }

    [Theory]
    [InlineData("https://127.0.0.1/private.zip")]
    [InlineData("http://downloads.example.test/insecure.zip")]
    [InlineData("https://localhost/private.zip")]
    public async Task DownloadAndValidateAsync_SecondRedirectToDisallowedTarget_IsNeverRequested(string target)
    {
        using var temporary = new TemporaryDirectory();
        var calls = 0;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            calls++;
            if (calls == 1)
            {
                return Task.FromResult(CreateRedirect("/allowed-hop.zip"));
            }

            if (calls == 2)
            {
                return Task.FromResult(CreateRedirect(target));
            }

            throw new InvalidOperationException("Disallowed redirect target must not be requested.");
        });
        using var client = new HttpClient(handler);

        var result = await CreateService(temporary, client, DownloadUrl)
            .DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.Unsupported, result.Status);
        Assert.Equal(2, handler.CallCount);
        Assert.Equal(new Uri("https://downloads.example.test/allowed-hop.zip"), handler.LastRequestUri);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Theory]
    [InlineData("http://downloads.example.test/a.zip")]
    [InlineData("ftp://downloads.example.test/a.zip")]
    [InlineData("https://user:password@downloads.example.test/a.zip")]
    [InlineData("https://localhost/a.zip")]
    [InlineData("https://sub.localhost/a.zip")]
    [InlineData("https://localhost./a.zip")]
    [InlineData("https://127.0.0.1/a.zip")]
    [InlineData("https://192.168.1.1/a.zip")]
    [InlineData("https://[::1]/a.zip")]
    [InlineData("https://[fe80::1]/a.zip")]
    public void DownloadAddressPolicy_IsAllowedUri_RejectsNonHttpsAndLocalTargets(string url)
    {
        Assert.False(DownloadAddressPolicy.IsAllowedUri(new Uri(url)));
    }

    [Theory]
    [InlineData("https://downloads.example.test/a.zip")]
    [InlineData("https://8.8.8.8/a.zip")]
    [InlineData("https://[2606:4700:4700::1111]/a.zip")]
    public void DownloadAddressPolicy_IsAllowedUri_AllowsPublicHttpsTargets(string url)
    {
        Assert.True(DownloadAddressPolicy.IsAllowedUri(new Uri(url)));
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700::1111", true)]
    [InlineData("64:ff9b::808:808", true)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("64:ff9b::a00:1", false)]
    [InlineData("64:ff9b::7f00:1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("198.18.0.1", false)]
    [InlineData("192.0.2.1", false)]
    [InlineData("203.0.113.1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::", false)]
    [InlineData("2001::1", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("2002:7f00:1::", false)]
    [InlineData("3fff::1", false)]
    public void DownloadAddressPolicy_ClassifiesAddresses(string address, bool expected)
    {
        Assert.Equal(expected, DownloadAddressPolicy.IsPublicAddress(IPAddress.Parse(address)));
    }

    [Fact]
    public async Task ProductionClient_RefusesToConnectToLoopbackName()
    {
        using var client = ModArchiveDownloadService.CreateHttpClient();
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        await Assert.ThrowsAnyAsync<HttpRequestException>(
            () => client.GetAsync($"http://localhost:{port}/"));

        Assert.False(listener.Pending());
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
        using var handler = ModArchiveDownloadService.CreateHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
        Assert.False(handler.UseCookies);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
        Assert.NotNull(handler.ConnectCallback);
        Assert.Equal(TimeSpan.FromSeconds(30), handler.ConnectTimeout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DownloadAndValidateAsync_FlushOrCloseFailure_IsStorageErrorAndCleansUp(bool failOnClose)
    {
        using var temporary = new TemporaryDirectory();
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(CreateZipArchive("a.txt", "x"))));
        using var client = new HttpClient(handler);
        var service = new ModArchiveDownloadService(
            new StubScenarioCatalog(CreateFoundTarget()),
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path },
            path => new DiskFullStream(path, failOnClose));

        var result = await service.DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(ModArchiveDownloadStatus.StorageError, result.Status);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_IdleBodyOrSilentServer_TimesOut()
    {
        using var temporary = new TemporaryDirectory();
        var options = new ModArchiveDownloadOptions
        {
            TemporaryRoot = temporary.Path,
            HeaderTimeout = TimeSpan.FromMilliseconds(200),
            IdleTimeout = TimeSpan.FromMilliseconds(200)
        };
        var stalledBody = new StubHttpMessageHandler((_, _) => Task.FromResult(CreateResponse(
            new StallingStream(new TaskCompletionSource()), includeContentLength: false)));
        var silent = new StubHttpMessageHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new HttpResponseMessage();
        });

        foreach (var handler in new[] { stalledBody, silent })
        {
            using var client = new HttpClient(handler);
            var result = await new ModArchiveDownloadService(
                    new StubScenarioCatalog(CreateFoundTarget()), client, options)
                .DownloadAndValidateAsync("game-one-mod", "1.2.0")
                .WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(ModArchiveDownloadStatus.NetworkError, result.Status);
            AssertNoTemporaryEntries(temporary.Path);
        }
    }

    [Theory]
    [InlineData(20_000, null, ModArchiveDownloadStatus.Succeeded)]
    [InlineData(20_001, null, ModArchiveDownloadStatus.ArchiveTooManyEntries)]
    [InlineData(20_001, 1, ModArchiveDownloadStatus.ArchiveTooManyEntries)]
    [InlineData(3, 1, ModArchiveDownloadStatus.ArchiveCorrupted)]
    [InlineData(3, 65_535, ModArchiveDownloadStatus.ArchiveFormatUnsupported)]
    public async Task DownloadAndValidateAsync_EntryLimitIgnoresDeclaredCount(
        int entryCount,
        int? declaredCount,
        ModArchiveDownloadStatus expected)
    {
        using var temporary = new TemporaryDirectory();
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var index = 0; index < entryCount; index++)
            {
                archive.CreateEntry($"{index}");
            }
        }

        var bytes = stream.ToArray();
        if (declaredCount is { } declared)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(bytes.Length - 14, 2), (ushort)declared);
            BitConverter.TryWriteBytes(bytes.AsSpan(bytes.Length - 12, 2), (ushort)declared);
        }

        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(CreateResponse(bytes)));
        using var client = new HttpClient(handler);

        var result = await CreateService(temporary, client, DownloadUrl)
            .DownloadAndValidateAsync("game-one-mod", "1.2.0");

        Assert.Equal(expected, result.Status);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_Zip64LocatorWithNonOverflowingLegacyFields_RejectsAsUnsupportedFormat()
    {
        using var temporary = new TemporaryDirectory();
        var archive = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var withZip64 = InsertZip64EndRecords(archive);

        var result = await DownloadArchiveAsync(temporary, withZip64);

        Assert.Equal(ModArchiveDownloadStatus.ArchiveFormatUnsupported, result.Status);
        Assert.Null(result.ArchivePath);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Theory]
    [InlineData("disk")]
    [InlineData("directory-disk")]
    [InlineData("entries-on-disk")]
    [InlineData("entry-disk")]
    public async Task DownloadAndValidateAsync_MultiDiskZip_RejectsAsUnsupportedFormat(string field)
    {
        using var temporary = new TemporaryDirectory();
        var archive = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var patched = field switch
        {
            "disk" => PatchEocdUInt16(archive, 4, 1),
            "directory-disk" => PatchEocdUInt16(archive, 6, 1),
            "entries-on-disk" => PatchEocdUInt16(archive, 8, 0),
            "entry-disk" => PatchCentralHeaderUInt16(archive, 34, 1),
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };

        var result = await DownloadArchiveAsync(temporary, patched);

        Assert.Equal(ModArchiveDownloadStatus.ArchiveFormatUnsupported, result.Status);
        Assert.Null(result.ArchivePath);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_CentralDirectoryOffsetBeyondEocd_RejectsAsCorrupted()
    {
        using var temporary = new TemporaryDirectory();
        var archive = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var eocdOffset = FindEndOfCentralDirectoryOffset(archive);
        var patched = PatchEocdUInt32(archive, 16, (uint)(eocdOffset + 1));

        var result = await DownloadArchiveAsync(temporary, patched);

        Assert.Equal(ModArchiveDownloadStatus.ArchiveCorrupted, result.Status);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_CentralDirectorySizeBeyondEocd_RejectsAsCorrupted()
    {
        using var temporary = new TemporaryDirectory();
        var archive = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var eocdOffset = FindEndOfCentralDirectoryOffset(archive);
        var actualSize = BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(eocdOffset + 12));
        var patched = PatchEocdUInt32(archive, 12, actualSize + 1);

        var result = await DownloadArchiveAsync(temporary, patched);

        Assert.Equal(ModArchiveDownloadStatus.ArchiveCorrupted, result.Status);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_CentralDirectoryOffsetPlusSizeOverflow_RejectsAsCorrupted()
    {
        using var temporary = new TemporaryDirectory();
        var archive = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var eocdOffset = FindEndOfCentralDirectoryOffset(archive);
        var actualOffset = BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(eocdOffset + 16));
        Assert.NotEqual(0u, actualOffset);
        var wrappingSize = unchecked(0u - actualOffset);
        Assert.NotEqual(uint.MaxValue, wrappingSize);
        var patched = PatchEocdUInt32(archive, 12, wrappingSize);

        var result = await DownloadArchiveAsync(temporary, patched);

        Assert.Equal(ModArchiveDownloadStatus.ArchiveCorrupted, result.Status);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_CentralDirectoryDeclaredSizeMismatch_RejectsAsCorrupted()
    {
        using var temporary = new TemporaryDirectory();
        var archive = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var eocdOffset = FindEndOfCentralDirectoryOffset(archive);
        var actualSize = BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(eocdOffset + 12));
        Assert.True(actualSize > 0);
        var patched = PatchEocdUInt32(archive, 12, actualSize - 1);

        var result = await DownloadArchiveAsync(temporary, patched);

        Assert.Equal(ModArchiveDownloadStatus.ArchiveCorrupted, result.Status);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_CentralDirectoryHeaderExceedsDeclaredSize_RejectsAsCorrupted()
    {
        using var temporary = new TemporaryDirectory();
        var archive = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var patched = PatchCentralHeaderUInt16(archive, 28, ushort.MaxValue);

        var result = await DownloadArchiveAsync(temporary, patched);

        Assert.Equal(ModArchiveDownloadStatus.ArchiveCorrupted, result.Status);
        AssertNoTemporaryEntries(temporary.Path);
    }

    [Fact]
    public async Task DownloadAndValidateAsync_GapBeforeEocd_RejectsAsCorrupted()
    {
        using var temporary = new TemporaryDirectory();
        var archive = CreateZipArchive("payload/dinput8.dll", "library bytes");
        var eocdOffset = FindEndOfCentralDirectoryOffset(archive);
        var patched = new byte[archive.Length + 1];
        archive.AsSpan(0, eocdOffset).CopyTo(patched);
        patched[eocdOffset] = 0;
        archive.AsSpan(eocdOffset).CopyTo(patched.AsSpan(eocdOffset + 1));

        var result = await DownloadArchiveAsync(temporary, patched);

        Assert.Equal(ModArchiveDownloadStatus.ArchiveCorrupted, result.Status);
        AssertNoTemporaryEntries(temporary.Path);
    }

    private static async Task<ModArchiveDownloadResult> DownloadArchiveAsync(
        TemporaryDirectory temporary,
        byte[] archiveBytes)
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(archiveBytes)));
        using var client = new HttpClient(handler);
        return await CreateService(temporary, client, DownloadUrl)
            .DownloadAndValidateAsync("game-one-mod", "1.2.0");
    }

    private static ModArchiveDownloadService CreateService(
        TemporaryDirectory temporary,
        HttpClient client,
        string url)
    {
        return new ModArchiveDownloadService(
            new StubScenarioCatalog(CreateFoundTarget(downloadUrl: url)),
            client,
            new ModArchiveDownloadOptions { TemporaryRoot = temporary.Path });
    }

    private static HttpResponseMessage CreateRedirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    private sealed class DiskFullStream(string path, bool failOnClose)
        : FileStream(path, FileMode.CreateNew, FileAccess.Write)
    {
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return failOnClose ? Task.CompletedTask : throw new IOException("disk full");
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            if (failOnClose)
            {
                throw new IOException("disk full");
            }
        }
    }

    private static InstallTargetLookupResult CreateFoundTarget(
        string? downloadUrl = DownloadUrl,
        string? expectedSha256 = null)
    {
        return new InstallTargetLookupResult(
            InstallScenarioLookupStatus.Found,
            "game-one-mod",
            "1.2.0",
            "Game One Mod",
            CompatibilityTrustStatus.Known,
            downloadUrl,
            expectedSha256,
            CreateScenario(),
            []);
    }

    private static InstallScenario CreateScenario()
    {
        return new InstallScenario(
            1,
            "game-one-mod-1.2.0",
            "game-one-mod",
            "1.2.0",
            [
                new InstallScenarioAction(
                    "copy-dinput8",
                    InstallScenarioOperation.CopyFile,
                    "payload/dinput8.dll",
                    "Binaries/Win64/dinput8.dll",
                    InstallScenarioBackupPolicy.IfExists)
            ]);
    }

    private static byte[] CreateZipArchive(string entryName, string content)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var entryStream = entry.Open())
            {
                var bytes = Encoding.UTF8.GetBytes(content);
                entryStream.Write(bytes);
            }

            archive.CreateEntry("empty-folder/");
        }

        return stream.ToArray();
    }

    private static byte[] CorruptCentralDirectoryCrc(byte[] archiveBytes)
    {
        var centralDirectoryOffset = FindCentralDirectoryOffset(archiveBytes);
        var corrupted = (byte[])archiveBytes.Clone();
        corrupted[centralDirectoryOffset + 16] ^= 0xFF;
        return corrupted;
    }

    private static byte[] PatchCentralDirectoryUncompressedSize(byte[] archiveBytes, uint size)
    {
        var centralDirectoryOffset = FindCentralDirectoryOffset(archiveBytes);
        var patched = (byte[])archiveBytes.Clone();
        BitConverter.TryWriteBytes(patched.AsSpan(centralDirectoryOffset + 24, 4), size);
        return patched;
    }

    private static byte[] PatchEocdUInt16(byte[] archiveBytes, int relativeOffset, ushort value)
    {
        var eocdOffset = FindEndOfCentralDirectoryOffset(archiveBytes);
        var patched = (byte[])archiveBytes.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(patched.AsSpan(eocdOffset + relativeOffset, 2), value);
        return patched;
    }

    private static byte[] PatchEocdUInt32(byte[] archiveBytes, int relativeOffset, uint value)
    {
        var eocdOffset = FindEndOfCentralDirectoryOffset(archiveBytes);
        var patched = (byte[])archiveBytes.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(patched.AsSpan(eocdOffset + relativeOffset, 4), value);
        return patched;
    }

    private static byte[] PatchCentralHeaderUInt16(byte[] archiveBytes, int relativeOffset, ushort value)
    {
        var centralDirectoryOffset = FindCentralDirectoryOffset(archiveBytes);
        var patched = (byte[])archiveBytes.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(
            patched.AsSpan(centralDirectoryOffset + relativeOffset, 2),
            value);
        return patched;
    }

    private static int FindEndOfCentralDirectoryOffset(byte[] archiveBytes)
    {
        for (var index = archiveBytes.Length - 22; index >= 0; index--)
        {
            if (archiveBytes[index] == 0x50
                && archiveBytes[index + 1] == 0x4B
                && archiveBytes[index + 2] == 0x05
                && archiveBytes[index + 3] == 0x06)
            {
                return index;
            }
        }

        throw new InvalidOperationException("End of central directory record not found.");
    }

    private static byte[] InsertZip64EndRecords(byte[] archiveBytes)
    {
        var eocdOffset = FindEndOfCentralDirectoryOffset(archiveBytes);
        var eocd = archiveBytes.AsSpan(eocdOffset);
        Assert.Equal(22, eocd.Length);
        var disk = BinaryPrimitives.ReadUInt16LittleEndian(eocd[4..]);
        var directoryDisk = BinaryPrimitives.ReadUInt16LittleEndian(eocd[6..]);
        var entriesOnDisk = BinaryPrimitives.ReadUInt16LittleEndian(eocd[8..]);
        var entries = BinaryPrimitives.ReadUInt16LittleEndian(eocd[10..]);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(eocd[12..]);
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(eocd[16..]);
        Assert.Equal((ushort)0, disk);
        Assert.Equal((ushort)0, directoryDisk);
        Assert.Equal(entries, entriesOnDisk);
        Assert.NotEqual(ushort.MaxValue, entries);
        Assert.NotEqual(uint.MaxValue, size);
        Assert.NotEqual(uint.MaxValue, offset);

        var zip64Eocd = new byte[56];
        "PK\u0006\u0006"u8.CopyTo(zip64Eocd);
        BinaryPrimitives.WriteUInt64LittleEndian(zip64Eocd.AsSpan(4), 44);
        BinaryPrimitives.WriteUInt16LittleEndian(zip64Eocd.AsSpan(12), 45);
        BinaryPrimitives.WriteUInt16LittleEndian(zip64Eocd.AsSpan(14), 45);
        BinaryPrimitives.WriteUInt32LittleEndian(zip64Eocd.AsSpan(16), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(zip64Eocd.AsSpan(20), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(zip64Eocd.AsSpan(24), entries);
        BinaryPrimitives.WriteUInt64LittleEndian(zip64Eocd.AsSpan(32), entries);
        BinaryPrimitives.WriteUInt64LittleEndian(zip64Eocd.AsSpan(40), size);
        BinaryPrimitives.WriteUInt64LittleEndian(zip64Eocd.AsSpan(48), offset);

        var locator = new byte[20];
        "PK\u0006\u0007"u8.CopyTo(locator);
        BinaryPrimitives.WriteUInt32LittleEndian(locator.AsSpan(4), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(locator.AsSpan(8), (ulong)eocdOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(locator.AsSpan(16), 1);

        var result = new byte[archiveBytes.Length + zip64Eocd.Length + locator.Length];
        archiveBytes.AsSpan(0, eocdOffset).CopyTo(result);
        zip64Eocd.CopyTo(result.AsSpan(eocdOffset));
        locator.CopyTo(result.AsSpan(eocdOffset + zip64Eocd.Length));
        eocd.CopyTo(result.AsSpan(eocdOffset + zip64Eocd.Length + locator.Length));
        return result;
    }

    private static int FindCentralDirectoryOffset(byte[] archiveBytes)
    {
        var centralDirectoryOffset = FindBytes(archiveBytes, [0x50, 0x4B, 0x01, 0x02]);
        Assert.True(centralDirectoryOffset >= 0);
        return centralDirectoryOffset;
    }

    private static int FindBytes(byte[] haystack, byte[] needle)
    {
        for (var index = 0; index <= haystack.Length - needle.Length; index++)
        {
            var found = true;
            for (var offset = 0; offset < needle.Length; offset++)
            {
                if (haystack[index + offset] != needle[offset])
                {
                    found = false;
                    break;
                }
            }

            if (found)
            {
                return index;
            }
        }

        return -1;
    }

    private static string ComputeSha256(byte[] content)
    {
        return Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
    }

    private static HttpResponseMessage CreateResponse(
        byte[] content,
        bool includeContentLength = true)
    {
        return CreateResponse(new MemoryStream(content, writable: false), includeContentLength);
    }

    private static HttpResponseMessage CreateResponse(
        Stream stream,
        bool includeContentLength = true,
        long? contentLength = null)
    {
        var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        if (includeContentLength)
        {
            content.Headers.ContentLength = contentLength ?? (stream.CanSeek ? stream.Length : null);
        }
        else
        {
            content.Headers.ContentLength = null;
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = content
        };
    }

    private static void AssertNoTemporaryEntries(string temporaryRoot)
    {
        if (Directory.Exists(temporaryRoot))
        {
            Assert.Empty(Directory.EnumerateFileSystemEntries(temporaryRoot));
        }
    }

    private sealed class StubScenarioCatalog(InstallTargetLookupResult target) : IInstallScenarioCatalog
    {
        public int TargetCallCount { get; private set; }

        public string? LastModId { get; private set; }

        public string? LastModVersion { get; private set; }

        public async Task<InstallScenarioLookupResult> GetInstallScenarioAsync(
            string modId,
            string modVersion,
            CancellationToken cancellationToken = default)
        {
            var targetResult = await GetInstallTargetAsync(modId, modVersion, cancellationToken);
            return new InstallScenarioLookupResult(
                targetResult.Status,
                targetResult.Scenario,
                targetResult.Issues);
        }

        public Task<InstallTargetLookupResult> GetInstallTargetAsync(
            string modId,
            string modVersion,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TargetCallCount++;
            LastModId = modId;
            LastModVersion = modVersion;
            return Task.FromResult(target);
        }
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        public HttpMethod? LastMethod { get; private set; }

        public Uri? LastRequestUri { get; private set; }

        public IReadOnlyList<string> LastAcceptHeaders { get; private set; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastMethod = request.Method;
            LastRequestUri = request.RequestUri;
            LastAcceptHeaders = request.Headers.Accept
                .Select(header => header.MediaType ?? string.Empty)
                .ToArray();
            return await responder(request, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class CountingStream(byte[] content, int chunkSize) : Stream
    {
        private int _position;

        public long TotalBytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_position >= content.Length)
            {
                return 0;
            }

            var bytesToCopy = Math.Min(Math.Min(buffer.Length, chunkSize), content.Length - _position);
            content.AsSpan(_position, bytesToCopy).CopyTo(buffer.Span);
            _position += bytesToCopy;
            TotalBytesRead += bytesToCopy;
            await Task.Yield();
            return bytesToCopy;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class StallingStream(TaskCompletionSource started) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class FailingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new IOException("simulated stream failure");
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new IOException("simulated stream failure");
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }
}

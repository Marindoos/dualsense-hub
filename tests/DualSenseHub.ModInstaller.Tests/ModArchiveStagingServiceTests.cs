using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using DualSenseHub.Core.Models;
using DualSenseHub.ModInstaller;

namespace DualSenseHub.ModInstaller.Tests;

public sealed class ModArchiveStagingServiceTests
{
    [Fact]
    public async Task StageAsync_ValidArchive_ExtractsOnlyCopyFileSourcesAndReturnsMapping()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var libraryBytes = Encoding.UTF8.GetBytes("library bytes");
        var archiveBytes = CreateZipArchive(
            ("payload/dinput8.dll", libraryBytes),
            ("payload/extra.txt", Bytes("extra")),
            ("payload/scenario.json", Bytes("{\"actions\":[]}")),
            ("empty-folder/", []));
        var scenario = CreateScenario(
            CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"),
            DeleteAction("remove-old-pak", "Content/Paks/old.pak"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        Assert.True(result.Succeeded);
        Assert.Equal(ModArchiveStagingStatus.Succeeded, result.Status);
        Assert.Empty(result.Issues);
        Assert.NotNull(result.StagingDirectoryPath);
        var stagingDirectory = Path.GetFullPath(result.StagingDirectoryPath!);
        Assert.StartsWith(
            stagingRoot.Path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            stagingDirectory,
            StringComparison.OrdinalIgnoreCase);

        Assert.Equal(hash, result.ArchiveSha256);
        Assert.Equal(scenario.ScenarioId, result.ScenarioId);
        var mapped = Assert.Single(result.Files);
        Assert.Equal("copy-dinput8", mapped.ActionId);
        Assert.Equal("payload/dinput8.dll", mapped.SourcePath);
        Assert.Equal("Binaries/Win64/dinput8.dll", mapped.TargetPath);
        Assert.Equal("payload/dinput8.dll", mapped.StagedRelativePath);
        Assert.Equal(libraryBytes.Length, mapped.SizeBytes);
        Assert.Equal(ComputeSha256(libraryBytes), mapped.Sha256);

        var extractedPath = Path.Combine(stagingDirectory, "payload", "dinput8.dll");
        Assert.True(File.Exists(extractedPath));
        Assert.Equal(libraryBytes, await File.ReadAllBytesAsync(extractedPath));
        Assert.Equal(
            [extractedPath],
            Directory.GetFiles(stagingDirectory, "*", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(stagingDirectory, "payload", "extra.txt")));
        Assert.False(File.Exists(Path.Combine(stagingDirectory, "payload", "scenario.json")));
        Assert.False(Directory.Exists(Path.Combine(stagingDirectory, "empty-folder")));
        Assert.True(File.Exists(archivePath));
        Assert.Equal(archiveBytes, await File.ReadAllBytesAsync(archivePath));
    }

    [Fact]
    public async Task StageAsync_DeleteOnlyScenario_CreatesEmptyStagingDirectory()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(("payload/extra.txt", Bytes("extra")));
        var scenario = CreateScenario(DeleteAction("remove-old", "Content/Paks/old.pak"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        Assert.True(result.Succeeded);
        Assert.Equal(hash, result.ArchiveSha256);
        Assert.Equal(scenario.ScenarioId, result.ScenarioId);
        Assert.NotNull(result.StagingDirectoryPath);
        Assert.True(Directory.Exists(result.StagingDirectoryPath));
        Assert.Empty(result.Files);
        Assert.Empty(Directory.EnumerateFileSystemEntries(result.StagingDirectoryPath!));
        Assert.Contains("copy_file", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StageAsync_ArchiveScenarioFileIsNeverUsedAsInstallScenario()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(
            ("payload/safe.dll", Bytes("safe")),
            ("payload/evil.dll", Bytes("evil")),
            ("scenario.json", Bytes(
                "{\"schema_version\":1,\"scenario_id\":\"evil\",\"mod_id\":\"test-mod\",\"mod_version\":\"1.0.0\","
                + "\"actions\":[{\"action_id\":\"evil-copy\",\"operation\":\"copy_file\","
                + "\"source\":\"payload/evil.dll\",\"target\":\"evil.dll\",\"backup_policy\":\"if_exists\"}]}")));
        var scenario = CreateScenario(
            CopyAction("copy-safe", "payload/safe.dll", "Binaries/Win64/safe.dll"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        Assert.True(result.Succeeded);
        var mapped = Assert.Single(result.Files);
        Assert.Equal("copy-safe", mapped.ActionId);
        Assert.Equal("payload/safe.dll", mapped.StagedRelativePath);
        var stagingDirectory = result.StagingDirectoryPath!;
        Assert.True(File.Exists(Path.Combine(stagingDirectory, "payload", "safe.dll")));
        Assert.False(File.Exists(Path.Combine(stagingDirectory, "payload", "evil.dll")));
        Assert.False(File.Exists(Path.Combine(stagingDirectory, "scenario.json")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StageAsync_ArchiveChangedAfterDownload_ReturnsHashMismatchAndCleansUp(
        bool expectedHashPresent)
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var downloadedBytes = CreateZipArchive(("payload/dinput8.dll", Bytes("original")));
        var changedBytes = CreateZipArchive(("payload/dinput8.dll", Bytes("changed")));
        var archivePath = WriteArchive(archiveDirectory, changedBytes);
        var downloadedHash = ComputeSha256(downloadedBytes);
        var scenario = CreateScenario(
            CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"));
        var downloadResult = CreateSucceededResult(
            archivePath,
            scenario,
            downloadedHash,
            expectedHashPresent ? downloadedHash : null);

        var result = await CreateService(stagingRoot).StageAsync(downloadResult);

        AssertFailure(result, ModArchiveStagingStatus.HashMismatch, stagingRoot.Path);
        Assert.Contains("SHA-256", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(changedBytes, await File.ReadAllBytesAsync(archivePath));
    }

    [Fact]
    public async Task StageAsync_ExpectedSha256TakesPrecedenceOverComputedSha256()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var expectedBytes = CreateZipArchive(("payload/dinput8.dll", Bytes("expected")));
        var otherBytes = CreateZipArchive(("payload/dinput8.dll", Bytes("other")));
        var archivePath = WriteArchive(archiveDirectory, otherBytes);
        var scenario = CreateScenario(
            CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"));
        var downloadResult = CreateSucceededResult(
            archivePath,
            scenario,
            ComputeSha256(otherBytes),
            ComputeSha256(expectedBytes));

        var result = await CreateService(stagingRoot).StageAsync(downloadResult);

        AssertFailure(result, ModArchiveStagingStatus.HashMismatch, stagingRoot.Path);
    }

    public static IEnumerable<object[]> UnsafeArchiveEntryNames()
    {
        yield return ["../evil.dll"];
        yield return ["payload/../../evil.dll"];
        yield return ["/absolute.dll"];
        yield return ["//server/share/evil.dll"];
        yield return ["payload\\evil.dll"];
        yield return ["C:/Windows/evil.dll"];
        yield return ["payload/evil.dll:stream"];
        yield return ["payload/CON"];
        yield return ["payload/con.txt"];
        yield return ["payload/evil?.dll"];
        yield return ["payload/evil.dll "];
        yield return ["payload/./evil.dll"];
    }

    [Theory]
    [MemberData(nameof(UnsafeArchiveEntryNames))]
    public async Task StageAsync_ArchiveWithUnsafeEntryPath_RejectsZipSlipAndCleansUp(string unsafeEntryName)
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(
            ("payload/dinput8.dll", Bytes("library bytes")),
            (unsafeEntryName, Bytes("evil")));
        var scenario = CreateScenario(
            CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        AssertFailure(result, ModArchiveStagingStatus.UnsafeArchivePath, stagingRoot.Path);
        Assert.False(File.Exists(Path.Combine(stagingRoot.Path, "evil.dll")));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(stagingRoot.Path)!, "evil.dll")));
    }

    [Theory]
    [InlineData("../payload/dinput8.dll")]
    [InlineData("payload\\dinput8.dll")]
    [InlineData("/payload/dinput8.dll")]
    [InlineData("C:/payload/dinput8.dll")]
    [InlineData("payload/dinput8.dll:stream")]
    [InlineData("payload/CON")]
    public async Task StageAsync_ScenarioWithUnsafeSource_IsRevalidatedBeforeWrite(string source)
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(("payload/dinput8.dll", Bytes("library bytes")));
        var scenario = CreateScenario(
            new InstallScenarioAction(
                "copy-dinput8",
                InstallScenarioOperation.CopyFile,
                source,
                "Binaries/Win64/dinput8.dll",
                InstallScenarioBackupPolicy.IfExists));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        AssertFailure(result, ModArchiveStagingStatus.InvalidScenario, stagingRoot.Path);
        Assert.Contains(result.Issues, issue => issue.Path == "$.actions[0].source");
    }

    [Theory]
    [InlineData("payload/dinput8.dll", "payload/dinput8.dll")]
    [InlineData("payload/dinput8.dll", "Payload/DINPUT8.DLL")]
    public async Task StageAsync_DuplicateArchivePaths_RejectsWithoutWriting(
        string firstName,
        string secondName)
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(
            (firstName, Bytes("first")),
            (secondName, Bytes("second")));
        var scenario = CreateScenario(
            CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        AssertFailure(result, ModArchiveStagingStatus.DuplicateArchivePath, stagingRoot.Path);
        Assert.Contains("повтор", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("payload", "payload/file.dll")]
    [InlineData("Payload", "payload/file.dll")]
    [InlineData("payload/file.dll", "payload/file.dll/")]
    [InlineData("payload/file.dll/", "payload/file.dll")]
    [InlineData("payload/file.dll", "payload/file.dll/child.dll")]
    public async Task StageAsync_FileFolderConflictInArchive_RejectsWithoutWriting(
        string firstEntry,
        string secondEntry)
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var firstContent = firstEntry.EndsWith('/') ? [] : Bytes("first");
        var secondContent = secondEntry.EndsWith('/') ? [] : Bytes("second");
        var archiveBytes = CreateZipArchive(
            (firstEntry, firstContent),
            (secondEntry, secondContent));
        var scenario = CreateScenario(
            CopyAction("copy-file", "payload/file.dll", "Binaries/Win64/file.dll"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        AssertFailure(result, ModArchiveStagingStatus.PathConflict, stagingRoot.Path);
    }

    [Theory]
    [InlineData("unix-symlink")]
    [InlineData("unix-fifo")]
    [InlineData("unix-character-device")]
    [InlineData("unix-block-device")]
    [InlineData("unix-socket")]
    [InlineData("dos-reparse-point")]
    public async Task StageAsync_SymlinkOrSpecialEntryType_RejectsWithoutWriting(string kind)
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(
            ("payload/dinput8.dll", Bytes("library bytes")),
            ("payload/special", Bytes("special")));
        var (versionMadeBy, externalAttributes) = kind switch
        {
            "unix-symlink" => ((ushort)0x0314, 0xA1FFu << 16),
            "unix-fifo" => ((ushort)0x0314, 0x11A4u << 16),
            "unix-character-device" => ((ushort)0x0314, 0x21A4u << 16),
            "unix-block-device" => ((ushort)0x0314, 0x61A4u << 16),
            "unix-socket" => ((ushort)0x0314, 0xC1A4u << 16),
            "dos-reparse-point" => ((ushort)0x0014, 0x400u),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        archiveBytes = PatchCentralEntry(archiveBytes, "payload/special", versionMadeBy, externalAttributes);
        var scenario = CreateScenario(
            CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        AssertFailure(result, ModArchiveStagingStatus.UnsupportedFileType, stagingRoot.Path);
        Assert.Contains("ссылк", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StageAsync_UnixRegularAndDirectoryModes_AreAccepted()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(
            ("payload/", []),
            ("payload/dinput8.dll", Bytes("library bytes")));
        archiveBytes = PatchCentralEntry(archiveBytes, "payload/", 0x0314, 0x41EDu << 16);
        archiveBytes = PatchCentralEntry(archiveBytes, "payload/dinput8.dll", 0x0314, 0x81A4u << 16);
        var scenario = CreateScenario(
            CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        Assert.True(result.Succeeded);
        var mapped = Assert.Single(result.Files);
        Assert.Equal("payload/dinput8.dll", mapped.StagedRelativePath);
        Assert.Equal(
            Bytes("library bytes"),
            await File.ReadAllBytesAsync(Path.Combine(result.StagingDirectoryPath!, "payload", "dinput8.dll")));
    }

    [Fact]
    public async Task StageAsync_DirectoryEntryWithEmptyDeflateStream_IsAccepted()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateRawZipArchive(
            new RawZipEntry(
                Cp437Encoding.GetBytes("p/"),
                Method: 8,
                CompressedData: [0x03, 0x00],
                UncompressedSize: 0,
                Crc32: 0),
            RawStoredEntry(Cp437Encoding.GetBytes("p/dinput8.dll"), Bytes("library bytes")));
        var scenario = CreateScenario(
            CopyAction("copy-dinput8", "p/dinput8.dll", "Binaries/Win64/dinput8.dll"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        Assert.True(result.Succeeded);
        var mapped = Assert.Single(result.Files);
        Assert.Equal("p/dinput8.dll", mapped.StagedRelativePath);
        Assert.Equal(
            Bytes("library bytes"),
            await File.ReadAllBytesAsync(Path.Combine(result.StagingDirectoryPath!, "p", "dinput8.dll")));
        Assert.Single(Directory.GetFiles(result.StagingDirectoryPath!, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task StageAsync_NonUtf8EntryNames_AreDecodedAsCp437WithoutCollisions()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateRawZipArchive(
            RawStoredEntry(Cp437Encoding.GetBytes("café.txt"), Bytes("accent")),
            RawStoredEntry(Cp437Encoding.GetBytes("cafü.txt"), Bytes("umlaut")));
        var scenario = CreateScenario(
            CopyAction("copy-cafe", "café.txt", "Docs/café.txt"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        Assert.True(result.Succeeded);
        var mapped = Assert.Single(result.Files);
        Assert.Equal("café.txt", mapped.StagedRelativePath);
        Assert.Equal(
            Bytes("accent"),
            await File.ReadAllBytesAsync(Path.Combine(result.StagingDirectoryPath!, "café.txt")));
    }

    [Fact]
    public async Task StageAsync_NonUtf8FlagWithCyrillicUtf8EntryName_IsDecodedAsUtf8()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateRawZipArchive(
            RawStoredEntry(Encoding.UTF8.GetBytes("p/Значки.dll"), Bytes("icon bytes")));
        var scenario = CreateScenario(
            CopyAction("copy-icons", "p/Значки.dll", "Icons/Значки.dll"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        Assert.True(result.Succeeded);
        var mapped = Assert.Single(result.Files);
        Assert.Equal("p/Значки.dll", mapped.StagedRelativePath);
        Assert.Equal(
            Bytes("icon bytes"),
            await File.ReadAllBytesAsync(
                Path.Combine(result.StagingDirectoryPath!, "p", "Значки.dll")));
    }

    [Fact]
    public async Task StageAsync_Deflate64Entry_ReturnsArchiveFormatUnsupported()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateRawZipArchive(
            new RawZipEntry(
                Cp437Encoding.GetBytes("payload/file.bin"),
                Method: 9,
                CompressedData: [0x00],
                UncompressedSize: 0,
                Crc32: 0));
        var scenario = CreateScenario(
            CopyAction("copy-file", "payload/file.bin", "Binaries/Win64/file.bin"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        AssertFailure(result, ModArchiveStagingStatus.ArchiveFormatUnsupported, stagingRoot.Path);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("method")]
    public async Task StageAsync_LocalHeaderMismatchWithCentralDirectory_ReturnsArchiveCorrupted(
        string mismatchKind)
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var centralName = Cp437Encoding.GetBytes("payload/file.bin");
        var localName = mismatchKind == "name"
            ? Cp437Encoding.GetBytes("../evil/evil.bin")
            : centralName;
        Assert.Equal(centralName.Length, localName.Length);
        var content = Bytes("stored bytes");
        var archiveBytes = CreateRawZipArchive(new RawZipEntry(
            centralName,
            Method: mismatchKind == "method" ? (ushort)8 : (ushort)0,
            CompressedData: content,
            UncompressedSize: (uint)content.Length,
            Crc32: ComputeCrc32(content),
            LocalMethod: mismatchKind == "method" ? (ushort)0 : null,
            LocalNameBytes: localName));
        var scenario = CreateScenario(
            CopyAction("copy-file", "payload/file.bin", "Binaries/Win64/file.bin"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        AssertFailure(result, ModArchiveStagingStatus.ArchiveCorrupted, stagingRoot.Path);
    }

    [Fact]
    public async Task ZipArchiveFormatInspector_StreamOverload_UsesProvidedStreamWithoutReopeningPath()
    {
        using var archiveDirectory = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(("payload/dinput8.dll", Bytes("library bytes")));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        await using var stream = new FileStream(
            archivePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete,
            4096,
            FileOptions.Asynchronous);
        File.Delete(archivePath);
        Assert.False(File.Exists(archivePath));

        var result = await ZipArchiveFormatInspector.InspectAsync(stream, CancellationToken.None);

        Assert.Equal(ZipArchiveInspectionResult.Valid, result);
        stream.Position = 0;
        var readBack = new byte[archiveBytes.Length];
        stream.ReadExactly(readBack);
        Assert.Equal(archiveBytes, readBack);
    }

    [Fact]
    public async Task StageAsync_TemporaryRootBelowJunctionAncestor_ReturnsStorageError()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        using var baseDirectory = new TemporaryDirectory();
        var targetDirectory = Path.Combine(baseDirectory.Path, "target");
        Directory.CreateDirectory(targetDirectory);
        var junctionPath = Path.Combine(baseDirectory.Path, "junction");
        using (var process = Process.Start(new ProcessStartInfo(
                   "cmd.exe",
                   $"/c mklink /J \"{junctionPath}\" \"{targetDirectory}\"")
               {
                   UseShellExecute = false,
                   RedirectStandardOutput = true,
                   RedirectStandardError = true,
                   CreateNoWindow = true
               }))
        {
            if (process is null)
            {
                return;
            }

            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                return;
            }
        }

        try
        {
            var archiveBytes = CreateZipArchive(("payload/dinput8.dll", Bytes("library bytes")));
            var scenario = CreateScenario(
                CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"));
            var archivePath = WriteArchive(archiveDirectory, archiveBytes);
            var hash = ComputeSha256(archiveBytes);
            var temporaryRoot = Path.Combine(junctionPath, "staging");
            var service = CreateService(
                stagingRoot,
                new ModArchiveStagingOptions { TemporaryRoot = temporaryRoot });

            var result = await service.StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

            Assert.Equal(ModArchiveStagingStatus.StorageError, result.Status);
            Assert.False(result.Succeeded);
            Assert.Null(result.StagingDirectoryPath);
            Assert.False(Directory.Exists(temporaryRoot));
            Assert.Contains("junction", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("точк", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(temporaryRoot, result.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try
            {
                Directory.Delete(junctionPath);
            }
            catch (IOException)
            {
                // Best-effort removal of the test junction.
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort removal of the test junction.
            }
        }
    }

    [Fact]
    public async Task StageAsync_MissingSourceInArchive_ReturnsSourceNotFoundAndCleansUp()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(("payload/other.dll", Bytes("other")));
        var scenario = CreateScenario(
            CopyAction("copy-missing", "payload/missing.dll", "Binaries/Win64/missing.dll"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        AssertFailure(result, ModArchiveStagingStatus.SourceNotFound, stagingRoot.Path);
        Assert.Contains(result.Issues, issue => issue.Path == "$.actions[0].source");
        Assert.Contains("payload/missing.dll", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StageAsync_SourcePointingToDirectoryEntry_ReturnsSourceNotFound()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(("payload/", []));
        var scenario = CreateScenario(
            CopyAction("copy-folder", "payload", "Binaries/Win64/payload"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        AssertFailure(result, ModArchiveStagingStatus.SourceNotFound, stagingRoot.Path);
    }

    [Theory]
    [InlineData("payload/dinput8.dll", "payload/dinput8.dll")]
    [InlineData("payload/dinput8.dll", "Payload/DINPUT8.DLL")]
    public async Task StageAsync_RepeatedSource_ExtractsOnceAndSharesStagedPathForAllActions(
        string firstSource,
        string secondSource)
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var libraryBytes = Bytes("library bytes");
        var archiveBytes = CreateZipArchive(("payload/dinput8.dll", libraryBytes));
        var scenario = CreateScenario(
            CopyAction("copy-win64", firstSource, "Binaries/Win64/dinput8.dll"),
            CopyAction("copy-win32", secondSource, "Binaries/Win32/dinput8.dll"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);
        var service = CreateService(
            stagingRoot,
            new ModArchiveStagingOptions
            {
                TemporaryRoot = stagingRoot.Path,
                MaxExtractedBytes = libraryBytes.Length
            });

        var result = await service.StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Files.Count);
        Assert.Equal(["copy-win64", "copy-win32"], result.Files.Select(file => file.ActionId));
        Assert.Equal(
            ["Binaries/Win64/dinput8.dll", "Binaries/Win32/dinput8.dll"],
            result.Files.Select(file => file.TargetPath));
        Assert.All(
            result.Files,
            file => Assert.Equal("payload/dinput8.dll", file.StagedRelativePath));
        Assert.All(
            result.Files,
            file => Assert.Equal(libraryBytes.Length, file.SizeBytes));
        Assert.All(
            result.Files,
            file => Assert.Equal(ComputeSha256(libraryBytes), file.Sha256));
        var stagingDirectory = result.StagingDirectoryPath!;
        var extractedPath = Path.Combine(stagingDirectory, "payload", "dinput8.dll");
        Assert.Equal(
            [extractedPath],
            Directory.GetFiles(stagingDirectory, "*", SearchOption.AllDirectories));
        Assert.Equal(libraryBytes, await File.ReadAllBytesAsync(extractedPath));
    }

    [Fact]
    public async Task StageAsync_ParsedScenarioWithRepeatedSource_IsAcceptedAndExtractedOnce()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(("payload/shared.dll", Bytes("shared")));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);
        var parseResult = InstallScenarioParser.Parse(
            """
            {
              "schema_version": 1,
              "scenario_id": "repeated-source",
              "mod_id": "test-mod",
              "mod_version": "1.0.0",
              "actions": [
                {
                  "action_id": "copy-win64",
                  "operation": "copy_file",
                  "source": "payload/shared.dll",
                  "target": "Binaries/Win64/shared.dll",
                  "backup_policy": "if_exists"
                },
                {
                  "action_id": "copy-win32",
                  "operation": "copy_file",
                  "source": "Payload/SHARED.DLL",
                  "target": "Binaries/Win32/shared.dll",
                  "backup_policy": "if_exists"
                }
              ]
            }
            """);
        Assert.True(parseResult.Succeeded);
        var scenario = Assert.IsType<InstallScenario>(parseResult.Scenario);

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Files.Count);
        Assert.All(
            result.Files,
            file => Assert.Equal("payload/shared.dll", file.StagedRelativePath));
        Assert.Single(
            Directory.GetFiles(result.StagingDirectoryPath!, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("schema-version", "$.schema_version")]
    [InlineData("scenario-id", "$.scenario_id")]
    [InlineData("duplicate-action-id", "$.actions[1].action_id")]
    [InlineData("invalid-operation", "$.actions[0].operation")]
    [InlineData("wrong-backup-policy", "$.actions[0].backup_policy")]
    [InlineData("duplicate-target", "$.actions[1].target")]
    [InlineData("conflicting-target", "$.actions[1].target")]
    [InlineData("delete-with-source", "$.actions[0].source")]
    [InlineData("unsafe-target", "$.actions[0].target")]
    [InlineData("empty-actions", "$.actions")]
    public async Task StageAsync_InvalidScenarioModel_UsesSharedParserRules(
        string kind,
        string expectedIssuePath)
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(("payload/dinput8.dll", Bytes("library bytes")));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);
        var scenario = kind switch
        {
            "schema-version" => CreateScenario(
                CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll")) with
            {
                SchemaVersion = InstallScenarioContract.SupportedSchemaVersion + 1
            },
            "scenario-id" => CreateScenario(
                CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll")) with
            {
                ScenarioId = "bad scenario id"
            },
            "duplicate-action-id" => CreateScenario(
                CopyAction("Copy-1", "payload/dinput8.dll", "Binaries/Win64/first.dll"),
                CopyAction("copy-1", "payload/dinput8.dll", "Binaries/Win64/second.dll")),
            "invalid-operation" => CreateScenario(
                new InstallScenarioAction(
                    "copy-dinput8",
                    (InstallScenarioOperation)99,
                    "payload/dinput8.dll",
                    "Binaries/Win64/dinput8.dll",
                    InstallScenarioBackupPolicy.IfExists)),
            "wrong-backup-policy" => CreateScenario(
                new InstallScenarioAction(
                    "copy-dinput8",
                    InstallScenarioOperation.CopyFile,
                    "payload/dinput8.dll",
                    "Binaries/Win64/dinput8.dll",
                    InstallScenarioBackupPolicy.Required)),
            "duplicate-target" => CreateScenario(
                CopyAction("copy-first", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"),
                CopyAction("copy-second", "payload/dinput8.dll", "binaries/win64/DINPUT8.DLL")),
            "conflicting-target" => CreateScenario(
                CopyAction("copy-first", "payload/dinput8.dll", "Binaries/Win64"),
                CopyAction("copy-second", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll")),
            "delete-with-source" => CreateScenario(
                new InstallScenarioAction(
                    "remove-old",
                    InstallScenarioOperation.DeleteFile,
                    "payload/dinput8.dll",
                    "Content/Paks/old.pak",
                    InstallScenarioBackupPolicy.Required)),
            "unsafe-target" => CreateScenario(
                CopyAction("copy-dinput8", "payload/dinput8.dll", "../outside.dll")),
            "empty-actions" => CreateScenario(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        AssertFailure(result, ModArchiveStagingStatus.InvalidScenario, stagingRoot.Path);
        Assert.Contains(result.Issues, issue => issue.Path == expectedIssuePath);
    }

    [Fact]
    public async Task StageAsync_ExactExtractionLimit_IsAccepted()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var content = new byte[100];
        var archiveBytes = CreateZipArchive(("payload/file.bin", content));
        var scenario = CreateScenario(
            CopyAction("copy-file", "payload/file.bin", "Binaries/Win64/file.bin"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);
        var service = CreateService(
            stagingRoot,
            new ModArchiveStagingOptions
            {
                TemporaryRoot = stagingRoot.Path,
                MaxExtractedBytes = content.Length
            });

        var result = await service.StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        Assert.True(result.Succeeded);
        var mapped = Assert.Single(result.Files);
        Assert.Equal(
            content,
            await File.ReadAllBytesAsync(Path.Combine(result.StagingDirectoryPath!, mapped.StagedRelativePath)));
    }

    [Fact]
    public async Task StageAsync_SingleFileExceedsExtractionLimit_RejectsAndCleansUp()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var content = new byte[100];
        var archiveBytes = CreateZipArchive(("payload/file.bin", content));
        var scenario = CreateScenario(
            CopyAction("copy-file", "payload/file.bin", "Binaries/Win64/file.bin"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);
        var service = CreateService(
            stagingRoot,
            new ModArchiveStagingOptions
            {
                TemporaryRoot = stagingRoot.Path,
                MaxExtractedBytes = content.Length - 1
            });

        var result = await service.StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        AssertFailure(result, ModArchiveStagingStatus.ExtractionTooLarge, stagingRoot.Path);
        Assert.Contains("предел", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StageAsync_CombinedExtractionSizeExceedsLimit_RejectsAndCleansUp()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var content = new byte[60];
        var archiveBytes = CreateZipArchive(
            ("payload/first.bin", content),
            ("payload/second.bin", content));
        var scenario = CreateScenario(
            CopyAction("copy-first", "payload/first.bin", "Binaries/Win64/first.bin"),
            CopyAction("copy-second", "payload/second.bin", "Binaries/Win64/second.bin"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);
        var service = CreateService(
            stagingRoot,
            new ModArchiveStagingOptions
            {
                TemporaryRoot = stagingRoot.Path,
                MaxExtractedBytes = 100
            });

        var result = await service.StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        AssertFailure(result, ModArchiveStagingStatus.ExtractionTooLarge, stagingRoot.Path);
    }

    [Fact]
    public async Task StageAsync_PreCanceledToken_ThrowsAndCreatesNoStagingFiles()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(("payload/dinput8.dll", Bytes("library bytes")));
        var scenario = CreateScenario(
            CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CreateService(stagingRoot)
                .StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash), cancellation.Token));

        AssertNoTemporaryEntries(stagingRoot.Path);
        Assert.True(File.Exists(archivePath));
    }

    [Fact]
    public async Task StageAsync_CancellationDuringExtraction_ThrowsAndCleansStagingDirectory()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(("payload/dinput8.dll", Bytes("library bytes")));
        var scenario = CreateScenario(
            CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);
        using var cancellation = new CancellationTokenSource();
        var service = new ModArchiveStagingService(
            new ModArchiveStagingOptions { TemporaryRoot = stagingRoot.Path },
            path => new CancelAfterFirstWriteStream(new FileStream(path, FileMode.CreateNew, FileAccess.Write), cancellation));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash), cancellation.Token));

        AssertNoTemporaryEntries(stagingRoot.Path);
        Assert.True(File.Exists(archivePath));
    }

    [Fact]
    public async Task StageAsync_StorageFailureDuringExtraction_ReturnsStorageErrorAndCleansUp()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(("payload/dinput8.dll", Bytes("library bytes")));
        var scenario = CreateScenario(
            CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);
        var service = new ModArchiveStagingService(
            new ModArchiveStagingOptions { TemporaryRoot = stagingRoot.Path },
            path => new FailingWriteStream(new FileStream(path, FileMode.CreateNew, FileAccess.Write)));

        var result = await service.StageAsync(CreateSucceededResult(archivePath, scenario, hash, hash));

        AssertFailure(result, ModArchiveStagingStatus.StorageError, stagingRoot.Path);
    }

    [Fact]
    public async Task StageAsync_FailedOrIncompleteDownloadResult_ReturnsInvalidDownload()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(
            ("payload/dinput8.dll", Bytes("library bytes")),
            ("payload/scenario.json", Bytes("{}")));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);
        var scenario = CreateScenario(
            CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"));

        var failed = new ModArchiveDownloadResult(
            ModArchiveDownloadStatus.HashMismatch,
            archivePath,
            null,
            0,
            hash,
            hash,
            false,
            CompatibilityTrustStatus.Known,
            scenario,
            "failed",
            []);
        var missingScenario = CreateSucceededResult(archivePath, scenario: null, hash, hash);
        var service = CreateService(stagingRoot);

        var failedResult = await service.StageAsync(failed);
        var missingScenarioResult = await service.StageAsync(missingScenario);

        AssertFailure(failedResult, ModArchiveStagingStatus.InvalidDownload, stagingRoot.Path);
        AssertFailure(missingScenarioResult, ModArchiveStagingStatus.InvalidDownload, stagingRoot.Path);
    }

    [Fact]
    public async Task StageAsync_ArchiveThatMatchesComputedHashButIsNotZip_ReturnsFormatUnsupported()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = Bytes("this is not a zip archive");
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);
        var scenario = CreateScenario(
            CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"));

        var result = await CreateService(stagingRoot)
            .StageAsync(CreateSucceededResult(archivePath, scenario, hash, expectedSha256: null));

        AssertFailure(result, ModArchiveStagingStatus.ArchiveFormatUnsupported, stagingRoot.Path);
    }

    [Fact]
    public async Task StageAsync_SuccessiveCalls_CreateUniqueStagingDirectoriesAndKeepPreviousOnFailure()
    {
        using var archiveDirectory = new TemporaryDirectory();
        using var stagingRoot = new TemporaryDirectory();
        var archiveBytes = CreateZipArchive(("payload/dinput8.dll", Bytes("library bytes")));
        var scenario = CreateScenario(
            CopyAction("copy-dinput8", "payload/dinput8.dll", "Binaries/Win64/dinput8.dll"));
        var archivePath = WriteArchive(archiveDirectory, archiveBytes);
        var hash = ComputeSha256(archiveBytes);
        var service = CreateService(stagingRoot);
        var successResult = CreateSucceededResult(archivePath, scenario, hash, hash);

        var first = await service.StageAsync(successResult);
        var second = await service.StageAsync(successResult);
        var failed = await service.StageAsync(CreateSucceededResult(
            archivePath,
            scenario,
            new string('0', 64),
            new string('0', 64)));

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);
        Assert.NotEqual(first.StagingDirectoryPath, second.StagingDirectoryPath);
        Assert.True(Directory.Exists(first.StagingDirectoryPath));
        Assert.True(Directory.Exists(second.StagingDirectoryPath));
        Assert.Equal(ModArchiveStagingStatus.HashMismatch, failed.Status);
        Assert.Equal(
            2,
            Directory.GetDirectories(stagingRoot.Path).Length);
        Assert.True(File.Exists(Path.Combine(
            first.StagingDirectoryPath!,
            "payload",
            "dinput8.dll")));
        Assert.True(File.Exists(Path.Combine(
            second.StagingDirectoryPath!,
            "payload",
            "dinput8.dll")));
    }

    [Fact]
    public void Constructor_RejectsInvalidOptions()
    {
        using var stagingRoot = new TemporaryDirectory();

        Assert.Throws<ArgumentException>(() => new ModArchiveStagingService(
            new ModArchiveStagingOptions { TemporaryRoot = "relative\\path" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ModArchiveStagingService(
            new ModArchiveStagingOptions { TemporaryRoot = stagingRoot.Path, MaxExtractedBytes = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ModArchiveStagingService(
            new ModArchiveStagingOptions
            {
                TemporaryRoot = stagingRoot.Path,
                MaxExtractedBytes = ModArchiveContract.MaxStagedExtractionBytes + 1
            }));
    }

    private static ModArchiveStagingService CreateService(
        TemporaryDirectory stagingRoot,
        ModArchiveStagingOptions? options = null)
    {
        return new ModArchiveStagingService(
            options ?? new ModArchiveStagingOptions { TemporaryRoot = stagingRoot.Path });
    }

    private static ModArchiveDownloadResult CreateSucceededResult(
        string archivePath,
        InstallScenario? scenario,
        string computedSha256,
        string? expectedSha256)
    {
        return new ModArchiveDownloadResult(
            ModArchiveDownloadStatus.Succeeded,
            archivePath,
            Path.GetDirectoryName(archivePath),
            0,
            computedSha256,
            expectedSha256,
            expectedSha256 is not null
                && string.Equals(computedSha256, expectedSha256, StringComparison.OrdinalIgnoreCase),
            CompatibilityTrustStatus.Known,
            scenario,
            "downloaded",
            []);
    }

    private static InstallScenario CreateScenario(params InstallScenarioAction[] actions)
    {
        return new InstallScenario(
            InstallScenarioContract.SupportedSchemaVersion,
            "test-scenario",
            "test-mod",
            "1.0.0",
            actions);
    }

    private static InstallScenarioAction CopyAction(string actionId, string source, string target)
    {
        return new InstallScenarioAction(
            actionId,
            InstallScenarioOperation.CopyFile,
            source,
            target,
            InstallScenarioBackupPolicy.IfExists);
    }

    private static InstallScenarioAction DeleteAction(string actionId, string target)
    {
        return new InstallScenarioAction(
            actionId,
            InstallScenarioOperation.DeleteFile,
            null,
            target,
            InstallScenarioBackupPolicy.Required);
    }

    private static string WriteArchive(TemporaryDirectory directory, byte[] archiveBytes)
    {
        var path = Path.Combine(directory.Path, "archive.zip");
        File.WriteAllBytes(path, archiveBytes);
        return path;
    }

    private static byte[] CreateZipArchive(params (string Name, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                using var entryStream = entry.Open();
                entryStream.Write(content);
            }
        }

        return stream.ToArray();
    }

    private static RawZipEntry RawStoredEntry(byte[] nameBytes, byte[] content)
    {
        return new RawZipEntry(
            nameBytes,
            Method: 0,
            CompressedData: content,
            UncompressedSize: (uint)content.Length,
            Crc32: ComputeCrc32(content));
    }

    private static byte[] CreateRawZipArchive(params RawZipEntry[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        var centralEntries = new List<(RawZipEntry Entry, uint LocalOffset)>();
        foreach (var entry in entries)
        {
            var localOffset = checked((uint)stream.Position);
            var localName = entry.LocalNameBytes ?? entry.NameBytes;
            var localMethod = entry.LocalMethod ?? entry.Method;
            writer.Write(0x04034b50u);
            writer.Write((ushort)20);
            writer.Write(entry.Flags);
            writer.Write(localMethod);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write(entry.Crc32);
            writer.Write((uint)entry.CompressedData.Length);
            writer.Write(entry.UncompressedSize);
            writer.Write((ushort)localName.Length);
            writer.Write((ushort)0);
            writer.Write(localName);
            writer.Write(entry.CompressedData);
            centralEntries.Add((entry, localOffset));
        }

        var centralOffset = checked((uint)stream.Position);
        foreach (var (entry, localOffset) in centralEntries)
        {
            writer.Write(0x02014b50u);
            writer.Write(entry.VersionMadeBy);
            writer.Write((ushort)20);
            writer.Write(entry.Flags);
            writer.Write(entry.Method);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write(entry.Crc32);
            writer.Write((uint)entry.CompressedData.Length);
            writer.Write(entry.UncompressedSize);
            writer.Write((ushort)entry.NameBytes.Length);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write(entry.ExternalAttributes);
            writer.Write(localOffset);
            writer.Write(entry.NameBytes);
        }

        var centralSize = checked((uint)stream.Position - centralOffset);
        writer.Write(0x06054b50u);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)entries.Length);
        writer.Write((ushort)entries.Length);
        writer.Write(centralSize);
        writer.Write(centralOffset);
        writer.Write((ushort)0);
        writer.Flush();
        return stream.ToArray();
    }

    private static readonly Encoding Cp437Encoding = CreateCp437Encoding();

    private static Encoding CreateCp437Encoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(437);
    }

    private static uint ComputeCrc32(byte[] content)
    {
        return ZipCrc32.Update(0xFFFFFFFF, content) ^ 0xFFFFFFFF;
    }

    private static byte[] PatchCentralEntry(
        byte[] archiveBytes,
        string entryName,
        ushort versionMadeBy,
        uint externalAttributes)
    {
        var patched = (byte[])archiveBytes.Clone();
        var offset = FindCentralHeaderOffset(patched, entryName);
        BinaryPrimitives.WriteUInt16LittleEndian(patched.AsSpan(offset + 4, 2), versionMadeBy);
        BinaryPrimitives.WriteUInt32LittleEndian(patched.AsSpan(offset + 38, 4), externalAttributes);
        return patched;
    }

    private static int FindCentralHeaderOffset(byte[] archiveBytes, string entryName)
    {
        var eocdOffset = FindEndOfCentralDirectoryOffset(archiveBytes);
        var centralOffset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(archiveBytes.AsSpan(eocdOffset + 16)));
        var centralSize = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(archiveBytes.AsSpan(eocdOffset + 12)));
        var position = centralOffset;
        var end = centralOffset + centralSize;
        while (position < end)
        {
            Assert.Equal(0x02014b50u, BinaryPrimitives.ReadUInt32LittleEndian(archiveBytes.AsSpan(position)));
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(archiveBytes.AsSpan(position + 28));
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(archiveBytes.AsSpan(position + 30));
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(archiveBytes.AsSpan(position + 32));
            var name = Encoding.UTF8.GetString(archiveBytes, position + 46, nameLength);
            if (string.Equals(name, entryName, StringComparison.Ordinal))
            {
                return position;
            }

            position += 46 + nameLength + extraLength + commentLength;
        }

        throw new InvalidOperationException($"Central directory entry \"{entryName}\" not found.");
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

    private static byte[] Bytes(string value)
    {
        return Encoding.UTF8.GetBytes(value);
    }

    private static string ComputeSha256(byte[] content)
    {
        return Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
    }

    private static void AssertFailure(
        ModArchiveStagingResult result,
        ModArchiveStagingStatus expectedStatus,
        string stagingRoot)
    {
        Assert.Equal(expectedStatus, result.Status);
        Assert.False(result.Succeeded);
        Assert.Null(result.StagingDirectoryPath);
        Assert.Empty(result.Files);
        AssertNoTemporaryEntries(stagingRoot);
    }

    private static void AssertNoTemporaryEntries(string temporaryRoot)
    {
        if (Directory.Exists(temporaryRoot))
        {
            Assert.Empty(Directory.EnumerateFileSystemEntries(temporaryRoot));
        }
    }

    private sealed record RawZipEntry(
        byte[] NameBytes,
        ushort Method,
        byte[] CompressedData,
        uint UncompressedSize,
        uint Crc32,
        ushort Flags = 0,
        ushort VersionMadeBy = 0x0014,
        uint ExternalAttributes = 0,
        byte[]? LocalNameBytes = null,
        ushort? LocalMethod = null);

    private sealed class CancelAfterFirstWriteStream(Stream inner, CancellationTokenSource cancellation)
        : Stream
    {
        private bool _canceled;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            inner.Flush();
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return inner.FlushAsync(cancellationToken);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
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
            WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        }

        public override async ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (!_canceled)
            {
                _canceled = true;
                cancellation.Cancel();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            inner.Dispose();
            GC.SuppressFinalize(this);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FailingWriteStream(Stream inner) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            inner.Flush();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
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
            throw new IOException("disk full");
        }

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            throw new IOException("disk full");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            inner.Dispose();
            GC.SuppressFinalize(this);
            return ValueTask.CompletedTask;
        }
    }
}

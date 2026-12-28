using DualSenseHub.ModInstaller;

namespace DualSenseHub.ModInstaller.Tests;

public sealed class InstallScenarioPathRulesTests
{
    [Theory]
    [InlineData("dinput8.dll")]
    [InlineData("Binaries/Win64/dinput8.dll")]
    [InlineData("Content/Paks/My Mod.pak")]
    [InlineData("folder.name/file-name_v1.2.dll")]
    [InlineData("a/b/c/d/e/f/g/h/i/j/k/l/m/n/o/file.txt")]
    [InlineData("mod/файл.dll")]
    public void TryValidateRelativePath_AcceptsSafeRelativeFilePaths(string path)
    {
        var valid = InstallScenarioPathRules.TryValidateRelativePath(path, out var normalized, out var error);

        Assert.True(valid, error);
        Assert.Equal(path, normalized);
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void TryValidateRelativePath_AcceptsMaximumSegmentLengthAndDepth()
    {
        var maxSegment = new string('a', InstallScenarioPathRules.MaxSegmentLength) + "/file.txt";
        var maxDepth = string.Join("/", Enumerable.Repeat("a", InstallScenarioPathRules.MaxDepth - 1)) + "/file.txt";

        Assert.True(InstallScenarioPathRules.TryValidateRelativePath(maxSegment, out _, out var segmentError), segmentError);
        Assert.True(InstallScenarioPathRules.TryValidateRelativePath(maxDepth, out _, out var depthError), depthError);
    }

    [Fact]
    public void TryValidateRelativePath_AcceptsExactMaximumPathLength()
    {
        var maxPath = new string('a', 79) + "/" + new string('b', 79) + "/" + new string('c', 80);

        Assert.Equal(InstallScenarioPathRules.MaxPathLength, maxPath.Length);
        var valid = InstallScenarioPathRules.TryValidateRelativePath(maxPath, out var normalized, out var error);

        Assert.True(valid, error);
        Assert.Equal(maxPath, normalized);
        Assert.Equal(string.Empty, error);
    }

    public static IEnumerable<object[]> UnsafePaths()
    {
        yield return ["", "пустым"];
        yield return ["   ", "пустым"];
        yield return [" payload/mod.dll", "пробелы в начале или в конце"];
        yield return ["payload/mod.dll ", "пробелы в начале или в конце"];
        yield return ["/payload/mod.dll", "не начинаться с '/'"];
        yield return ["//server/share/mod.dll", "не начинаться с '/'"];
        yield return ["payload/", "заканчиваться на '/'"];
        yield return ["payload//mod.dll", "пустые сегменты"];
        yield return ["payload\\mod.dll", "разделитель '/'"];
        yield return ["C:/Windows/system32/cmd.exe", "недопустимый для Windows символ"];
        yield return ["C:\\Windows\\x.dll", "разделитель '/'"];
        yield return ["\\\\server\\share\\mod.dll", "разделитель '/'"];
        yield return ["../evil.dll", "'.' и '..'"];
        yield return ["payload/../../evil.dll", "'.' и '..'"];
        yield return ["./payload/mod.dll", "'.' и '..'"];
        yield return ["payload/./mod.dll", "'.' и '..'"];
        yield return ["payload/file.dll:stream", "недопустимый для Windows символ"];
        yield return ["payload/file?.dll", "недопустимый для Windows символ"];
        yield return ["payload/file*.dll", "недопустимый для Windows символ"];
        yield return ["payload/file<.dll", "недопустимый для Windows символ"];
        yield return ["payload/file>.dll", "недопустимый для Windows символ"];
        yield return ["payload/file|.dll", "недопустимый для Windows символ"];
        yield return ["payload/file\".dll", "недопустимый для Windows символ"];
        yield return ["payload/CON", "зарезервированное имя устройства"];
        yield return ["payload/con.txt", "зарезервированное имя устройства"];
        yield return ["payload/NUL.dll", "зарезервированное имя устройства"];
        yield return ["payload/COM1", "зарезервированное имя устройства"];
        yield return ["payload/lpt9.log", "зарезервированное имя устройства"];
        yield return ["payload/CON .txt", "зарезервированное имя устройства"];
        yield return ["payload/NUL  .dll", "зарезервированное имя устройства"];
        yield return ["payload/aux .tar.gz", "зарезервированное имя устройства"];
        yield return ["payload/CoN .TXT", "зарезервированное имя устройства"];
        yield return ["payload/nul  .DLL", "зарезервированное имя устройства"];
        yield return ["payload/COM0", "зарезервированное имя устройства"];
        yield return ["payload/com0.LOG", "зарезервированное имя устройства"];
        yield return ["payload/LPT0", "зарезервированное имя устройства"];
        yield return ["payload/lpt0 .txt", "зарезервированное имя устройства"];
        yield return ["payload/COM¹", "зарезервированное имя устройства"];
        yield return ["payload/com¹.txt", "зарезервированное имя устройства"];
        yield return ["payload/COM²", "зарезервированное имя устройства"];
        yield return ["payload/COM³.dll", "зарезервированное имя устройства"];
        yield return ["payload/LPT¹", "зарезервированное имя устройства"];
        yield return ["payload/LPT²", "зарезервированное имя устройства"];
        yield return ["payload/lpt³ .log", "зарезервированное имя устройства"];
        yield return ["payload/CONIN$", "зарезервированное имя устройства"];
        yield return ["payload/conin$.TXT", "зарезервированное имя устройства"];
        yield return ["payload/CONOUT$", "зарезервированное имя устройства"];
        yield return ["payload/ConOut$ .dll", "зарезервированное имя устройства"];
        yield return ["payload/foo./bar.dll", "заканчиваться пробелом либо точкой"];
        yield return ["payload/foo /bar.dll", "заканчиваться пробелом либо точкой"];
        yield return ["payload/ foo.dll", "начинаться с пробела"];
        yield return ["payload/mod\n.dll", "управляющие символы"];
        yield return ["payload/mod\0.dll", "управляющие символы"];
    }

    [Theory]
    [MemberData(nameof(UnsafePaths))]
    public void TryValidateRelativePath_RejectsUnsafePaths(string path, string expectedErrorFragment)
    {
        var valid = InstallScenarioPathRules.TryValidateRelativePath(path, out var normalized, out var error);

        Assert.False(valid);
        Assert.Equal(string.Empty, normalized);
        Assert.Contains(expectedErrorFragment, error);
    }

    [Fact]
    public void TryValidateRelativePath_RejectsOversizedPathsAndSegmentsAndTooDeepPaths()
    {
        var tooLongPath = new string('a', 80) + "/" + new string('b', 80) + "/" + new string('c', 79);
        var tooLongSegment = new string('a', InstallScenarioPathRules.MaxSegmentLength + 1) + "/file.txt";
        var tooDeep = string.Join("/", Enumerable.Repeat("a", InstallScenarioPathRules.MaxDepth + 1)) + "/file.txt";

        Assert.False(InstallScenarioPathRules.TryValidateRelativePath(tooLongPath, out _, out var pathError));
        Assert.Contains(InstallScenarioPathRules.MaxPathLength.ToString(), pathError);

        Assert.False(InstallScenarioPathRules.TryValidateRelativePath(tooLongSegment, out _, out var segmentError));
        Assert.Contains(InstallScenarioPathRules.MaxSegmentLength.ToString(), segmentError);

        Assert.False(InstallScenarioPathRules.TryValidateRelativePath(tooDeep, out _, out var depthError));
        Assert.Contains(InstallScenarioPathRules.MaxDepth.ToString(), depthError);
    }
}

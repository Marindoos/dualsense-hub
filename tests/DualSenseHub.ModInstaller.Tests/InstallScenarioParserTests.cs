using System.Text;
using System.Text.Json;
using DualSenseHub.Core.Models;
using DualSenseHub.ModInstaller;

namespace DualSenseHub.ModInstaller.Tests;

public sealed class InstallScenarioParserTests
{
    [Fact]
    public void Parse_ValidCopyAndDeleteScenario_ReturnsValidatedModel()
    {
        const string json = """
            {
              "schema_version": 1,
              "scenario_id": "hades-dualsense-2.1",
              "mod_id": "local-mod",
              "mod_version": "2.1",
              "actions": [
                {
                  "action_id": "copy-dinput8",
                  "operation": "copy_file",
                  "source": "payload/Binaries/Win64/dinput8.dll",
                  "target": "Binaries/Win64/dinput8.dll",
                  "backup_policy": "if_exists"
                },
                {
                  "action_id": "remove-old-pak",
                  "operation": "delete_file",
                  "target": "Content/Paks/old.pak",
                  "backup_policy": "required"
                }
              ]
            }
            """;

        var result = ParseFromTempFile(json);

        Assert.True(result.Succeeded);
        Assert.Empty(result.Issues);
        var scenario = Assert.IsType<InstallScenario>(result.Scenario);
        Assert.Equal(1, scenario.SchemaVersion);
        Assert.Equal("hades-dualsense-2.1", scenario.ScenarioId);
        Assert.Equal("local-mod", scenario.ModId);
        Assert.Equal("2.1", scenario.ModVersion);
        Assert.Equal(2, scenario.Actions.Count);

        var copy = scenario.Actions[0];
        Assert.Equal("copy-dinput8", copy.ActionId);
        Assert.Equal(InstallScenarioOperation.CopyFile, copy.Operation);
        Assert.Equal("payload/Binaries/Win64/dinput8.dll", copy.SourcePath);
        Assert.Equal("Binaries/Win64/dinput8.dll", copy.TargetPath);
        Assert.Equal(InstallScenarioBackupPolicy.IfExists, copy.BackupPolicy);

        var delete = scenario.Actions[1];
        Assert.Equal("remove-old-pak", delete.ActionId);
        Assert.Equal(InstallScenarioOperation.DeleteFile, delete.Operation);
        Assert.Null(delete.SourcePath);
        Assert.Equal("Content/Paks/old.pak", delete.TargetPath);
        Assert.Equal(InstallScenarioBackupPolicy.Required, delete.BackupPolicy);
    }

    [Fact]
    public void SupportedOperations_AreMinimalFileAllowlist()
    {
        Assert.Equal(
            new[] { "copy_file", "delete_file" },
            InstallScenarioContract.SupportedOperations);
        Assert.Equal(
            new[] { "if_exists", "required" },
            InstallScenarioContract.SupportedBackupPolicies);
        Assert.Equal(2, Enum.GetValues<InstallScenarioOperation>().Length);
        Assert.Equal(2, Enum.GetValues<InstallScenarioBackupPolicy>().Length);
    }

    [Fact]
    public void Parse_DoesNotCreateOrModifyGameFiles()
    {
        using var temp = new TemporaryDirectory();
        var gameRoot = temp.Path + Path.DirectorySeparatorChar + "game";
        var originalPath = Path.Combine(gameRoot, "Binaries", "Win64", "dinput8.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(originalPath)!);
        File.WriteAllText(originalPath, "original-game-file");

        var scenarioPath = temp.WriteText(
            "scenario.json",
            MinimalDocument(
                CopyAction(
                    source: "payload/Binaries/Win64/dinput8.dll",
                    target: "Binaries/Win64/dinput8.dll")));

        var result = InstallScenarioParser.Parse(File.ReadAllText(scenarioPath));

        Assert.True(result.Succeeded);
        Assert.Equal("original-game-file", File.ReadAllText(originalPath));
        var files = Directory.GetFiles(gameRoot, "*", SearchOption.AllDirectories);
        Assert.Equal(new[] { originalPath }, files);
    }

    public static IEnumerable<object[]> UnknownOperations()
    {
        yield return ["execute"];
        yield return ["run"];
        yield return ["run_process"];
        yield return ["run_script"];
        yield return ["powershell"];
        yield return ["cmd"];
        yield return ["shell"];
        yield return ["command"];
        yield return ["load_dll"];
        yield return ["readme_instruction"];
        yield return ["COPY_FILE"];
        yield return [" copy_file "];
    }

    [Theory]
    [MemberData(nameof(UnknownOperations))]
    public void Parse_RejectsUnknownOperationsAndExecutionInstructions(string operation)
    {
        var json = MinimalDocument(
            CopyAction(operation: operation, source: "payload/file.dll", target: "mod/file.dll"));

        var result = ParseFromTempFile(json);

        AssertIssue(result, "$.actions[0].operation", "Неизвестная операция");
        Assert.Contains(
            result.Issues,
            issue => issue.Message.Contains("copy_file, delete_file", StringComparison.Ordinal));
    }

    public static IEnumerable<object[]> UnknownActionFields()
    {
        yield return ["command"];
        yield return ["script"];
        yield return ["arguments"];
        yield return ["readme"];
        yield return ["entrypoint"];
        yield return ["working_directory"];
    }

    [Fact]
    public void Parse_RejectsUnknownRootFields()
    {
        var json = MinimalDocument(CopyAction())[..^1] + ",\"commands\":[\"powershell\"]}";

        var result = ParseFromTempFile(json);

        AssertIssue(result, "$.commands", "Неизвестное поле схемы");
    }

    [Theory]
    [MemberData(nameof(UnknownActionFields))]
    public void Parse_RejectsUnknownActionFieldsAndInstructions(string field)
    {
        var action = CopyAction();
        var actionWithUnknownField = action[..^1]
            + "," + JsonSerializer.Serialize(field) + ":\"calc.exe\"}";
        var json = MinimalDocument(actionWithUnknownField);

        var result = ParseFromTempFile(json);

        AssertIssue(result, $"$.actions[0].{field}", "Неизвестное поле схемы");
    }

    [Fact]
    public void Parse_RejectsDuplicateRootAndActionFieldsAndActionIds()
    {
        var duplicateRoot = "{\"schema_version\":1,\"scenario_id\":\"a\",\"scenario_id\":\"b\","
            + "\"mod_id\":\"m\",\"mod_version\":\"1\",\"actions\":[" + CopyAction() + "]}";
        AssertIssue(ParseFromTempFile(duplicateRoot), "$.scenario_id", "Поле указано повторно.");

        const string duplicateActionField = """
            {
              "action_id": "copy-1",
              "operation": "copy_file",
              "source": "payload/a.dll",
              "target": "a.dll",
              "target": "b.dll",
              "backup_policy": "if_exists"
            }
            """;
        AssertIssue(
            ParseFromTempFile(MinimalDocument(duplicateActionField)),
            "$.actions[0].target",
            "Поле указано повторно.");

        var duplicateIds = MinimalDocument(
            CopyAction(actionId: "Copy-1", target: "a.dll")
            + ","
            + CopyAction(actionId: "copy-1", target: "b.dll"));
        AssertIssue(ParseFromTempFile(duplicateIds), "$.actions[1].action_id", "уже указан");
    }

    [Fact]
    public void Parse_RejectsDuplicateFieldEncodedWithUnicodeEscape()
    {
        var duplicateViaEscape = "{\"schema_version\":1,\"scenario_id\":\"a\",\"\\u0073cenario_id\":\"b\","
            + "\"mod_id\":\"m\",\"mod_version\":\"1\",\"actions\":[" + CopyAction() + "]}";

        AssertIssue(ParseFromTempFile(duplicateViaEscape), "$.scenario_id", "Поле указано повторно.");
    }

    [Theory]
    [InlineData("0", "Неподдерживаемая версия схемы")]
    [InlineData("2", "Неподдерживаемая версия схемы")]
    [InlineData("-1", "Неподдерживаемая версия схемы")]
    [InlineData("\"1\"", "Ожидается целое число")]
    [InlineData("1.0", "Ожидается целое число")]
    [InlineData("null", "Ожидается целое число")]
    public void Parse_RejectsUnsupportedOrInvalidSchemaVersion(string schemaVersionJson, string expectedMessage)
    {
        var json = MinimalDocument(CopyAction(), schemaVersionJson: schemaVersionJson);

        var result = ParseFromTempFile(json);

        AssertIssue(result, "$.schema_version", expectedMessage);
    }

    [Fact]
    public void Parse_RejectsMissingSchemaVersion()
    {
        var result = ParseFromTempFile(MinimalDocument(CopyAction(), schemaVersionJson: null));

        AssertIssue(result, "$.schema_version", "Обязательное поле отсутствует");
    }

    public static IEnumerable<object[]> MalformedJson()
    {
        yield return [""];
        yield return ["   "];
        yield return ["{"];
        yield return ["[]"];
        yield return ["null"];
        yield return ["{\"schema_version\":1,}"];
        yield return ["/* comment */ {}"];
    }

    [Theory]
    [MemberData(nameof(MalformedJson))]
    public void Parse_RejectsMalformedOrNonDocumentJson(string json)
    {
        var result = ParseFromTempFile(json);

        Assert.False(result.Succeeded);
        Assert.Null(result.Scenario);
        Assert.NotEmpty(result.Issues);
        Assert.Contains(result.Issues, issue => issue.Path == "$");
    }

    [Fact]
    public void Parse_RejectsBomAndTrailingGarbage()
    {
        AssertIssue(
            InstallScenarioParser.Parse("\uFEFF" + MinimalDocument(CopyAction())),
            "$",
            "Некорректный JSON");
        AssertIssue(
            ParseFromTempFile(MinimalDocument(CopyAction()) + "{}"),
            "$",
            "Некорректный JSON");
    }

    [Fact]
    public void Parse_RejectsLoneSurrogateEscapeWithoutThrowing()
    {
        var json = "{\"schema_version\":1,\"scenario_id\":\"s\",\"mod_id\":\"m\","
            + "\"mod_version\":\"\\uD800\",\"actions\":[" + CopyAction() + "]}";

        var result = ParseFromTempFile(json);

        Assert.False(result.Succeeded);
        Assert.Null(result.Scenario);
        Assert.NotEmpty(result.Issues);
    }

    [Fact]
    public void Parse_RejectsMissingRequiredRootFields()
    {
        AssertIssue(
            ParseFromTempFile(MinimalDocument(CopyAction(), scenarioId: null)),
            "$.scenario_id",
            "Обязательное поле отсутствует");
        AssertIssue(
            ParseFromTempFile(MinimalDocument(CopyAction(), modId: null)),
            "$.mod_id",
            "Обязательное поле отсутствует");
        AssertIssue(
            ParseFromTempFile(MinimalDocument(CopyAction(), modVersion: null)),
            "$.mod_version",
            "Обязательное поле отсутствует");
        AssertIssue(
            ParseFromTempFile(MinimalDocument(actionsJson: null)),
            "$.actions",
            "Обязательное поле отсутствует");
        AssertIssue(
            ParseFromTempFile(MinimalDocument(
                CopyAction(),
                scenarioId: null,
                modId: null,
                modVersion: null,
                schemaVersionJson: null)),
            "$.schema_version",
            "Обязательное поле отсутствует");
    }

    [Fact]
    public void Parse_RejectsMissingRequiredActionFields()
    {
        AssertIssue(
            ParseFromTempFile(MinimalDocument(CopyAction(actionId: null))),
            "$.actions[0].action_id",
            "Обязательное поле отсутствует");
        AssertIssue(
            ParseFromTempFile(MinimalDocument(CopyAction(operation: null, source: "payload/file.dll"))),
            "$.actions[0].operation",
            "Обязательное поле отсутствует");
        AssertIssue(
            ParseFromTempFile(MinimalDocument(DeleteAction(actionId: null))),
            "$.actions[0].action_id",
            "Обязательное поле отсутствует");
        AssertIssue(
            ParseFromTempFile(MinimalDocument(DeleteAction(operation: null))),
            "$.actions[0].operation",
            "Обязательное поле отсутствует");
    }

    [Theory]
    [InlineData("", "пустым")]
    [InlineData("bad id", "Идентификатор")]
    [InlineData("-bad", "Идентификатор")]
    [InlineData("сценарий", "Идентификатор")]
    public void Parse_RejectsInvalidScenarioIdentifier(string scenarioId, string expectedMessage)
    {
        var result = ParseFromTempFile(MinimalDocument(CopyAction(), scenarioId: scenarioId));

        AssertIssue(result, "$.scenario_id", expectedMessage);
    }

    [Fact]
    public void Parse_RejectsOversizedScenarioIdentifier()
    {
        var result = ParseFromTempFile(
            MinimalDocument(CopyAction(), scenarioId: new string('a', InstallScenarioContract.MaxIdentifierLength + 1)));

        AssertIssue(result, "$.scenario_id", InstallScenarioContract.MaxIdentifierLength.ToString());
    }

    [Theory]
    [InlineData("bad id", "Идентификатор")]
    [InlineData("_bad", "Идентификатор")]
    [InlineData("../bad", "Идентификатор")]
    [InlineData("", "Значение не должно быть пустым")]
    public void Parse_RejectsInvalidActionIdentifier(string actionId, string expectedMessage)
    {
        var result = ParseFromTempFile(MinimalDocument(CopyAction(actionId: actionId)));

        AssertIssue(result, "$.actions[0].action_id", expectedMessage);
    }

    [Fact]
    public void Parse_TrimsModIdAndModVersion()
    {
        var result = ParseFromTempFile(
            MinimalDocument(CopyAction(), modId: "  local-mod  ", modVersion: "  2.1  "));

        Assert.True(result.Succeeded);
        var scenario = Assert.IsType<InstallScenario>(result.Scenario);
        Assert.Equal("local-mod", scenario.ModId);
        Assert.Equal("2.1", scenario.ModVersion);
    }

    [Fact]
    public void Parse_RejectsOversizedActionIdentifier()
    {
        var actionId = new string('a', InstallScenarioContract.MaxIdentifierLength + 1);
        var result = ParseFromTempFile(MinimalDocument(CopyAction(actionId: actionId)));

        AssertIssue(result, "$.actions[0].action_id", InstallScenarioContract.MaxIdentifierLength.ToString());
    }

    [Theory]
    [InlineData("mod_id")]
    [InlineData("mod_version")]
    public void Parse_RejectsInvalidModMetadata(string field)
    {
        var empty = field == "mod_id"
            ? MinimalDocument(CopyAction(), modId: "   ")
            : MinimalDocument(CopyAction(), modVersion: "   ");
        AssertIssue(ParseFromTempFile(empty), $"$.{field}", "Значение не должно быть пустым");

        var control = field == "mod_id"
            ? MinimalDocument(CopyAction(), modId: "bad\nid")
            : MinimalDocument(CopyAction(), modVersion: "bad\nid");
        AssertIssue(ParseFromTempFile(control), $"$.{field}", "управляющие символы");

        var tooLong = new string('x', 129);
        var oversized = field == "mod_id"
            ? MinimalDocument(CopyAction(), modId: tooLong)
            : MinimalDocument(CopyAction(), modVersion: tooLong);
        AssertIssue(ParseFromTempFile(oversized), $"$.{field}", "не должна превышать");
    }

    [Fact]
    public void Parse_RejectsInvalidActionsContainer()
    {
        var actionsObject = "{\"schema_version\":1,\"scenario_id\":\"s\",\"mod_id\":\"m\","
            + "\"mod_version\":\"1\",\"actions\":{}}";
        AssertIssue(
            ParseFromTempFile(actionsObject),
            "$.actions",
            "Ожидается массив действий");

        AssertIssue(
            ParseFromTempFile(MinimalDocument(actionsJson: "")),
            "$.actions",
            "не должен быть пустым");

        AssertIssue(
            ParseFromTempFile(MinimalDocument(actionsJson: JsonSerializer.Serialize("not-an-object"))),
            "$.actions[0]",
            "Ожидается JSON-объект");
    }

    [Fact]
    public void Parse_AcceptsMaximumActionsCount()
    {
        var actions = Enumerable.Range(0, InstallScenarioContract.MaxActions)
            .Select(index => CopyAction(
                actionId: $"copy-{index}",
                source: $"payload/{index}.dll",
                target: $"mod/{index}.dll"));
        var json = MinimalDocument(string.Join(",", actions));

        var result = ParseFromTempFile(json);

        Assert.True(result.Succeeded);
        Assert.Empty(result.Issues);
        var scenario = Assert.IsType<InstallScenario>(result.Scenario);
        Assert.Equal(InstallScenarioContract.MaxActions, scenario.Actions.Count);
        Assert.Equal("copy-0", scenario.Actions[0].ActionId);
        Assert.Equal(
            $"mod/{InstallScenarioContract.MaxActions - 1}.dll",
            scenario.Actions[scenario.Actions.Count - 1].TargetPath);
    }

    [Fact]
    public void Parse_ReturnsReadOnlyActionsCollection()
    {
        var result = ParseFromTempFile(MinimalDocument(CopyAction(target: "mod/file.dll")));

        Assert.True(result.Succeeded);
        var scenario = Assert.IsType<InstallScenario>(result.Scenario);
        var actions = Assert.IsAssignableFrom<IList<InstallScenarioAction>>(scenario.Actions);
        Assert.True(actions.IsReadOnly);

        var original = Assert.Single(scenario.Actions);
        var malicious = new InstallScenarioAction(
            "evil",
            (InstallScenarioOperation)99,
            "payload/x.dll",
            "../../Windows/x.dll",
            InstallScenarioBackupPolicy.IfExists);

        Assert.Throws<NotSupportedException>(() => { actions[0] = malicious; });
        Assert.Throws<NotSupportedException>(() => actions.Add(malicious));
        Assert.Throws<NotSupportedException>(() => actions.Remove(original));
        Assert.Throws<NotSupportedException>(actions.Clear);

        var unchanged = Assert.Single(scenario.Actions);
        Assert.Same(original, unchanged);
        Assert.Equal("mod/file.dll", unchanged.TargetPath);
        Assert.Equal(InstallScenarioOperation.CopyFile, unchanged.Operation);
    }

    [Fact]
    public void Parse_RejectsTooManyActions()
    {
        var actions = Enumerable.Range(0, InstallScenarioContract.MaxActions + 1)
            .Select(index => CopyAction(
                actionId: $"copy-{index}",
                source: $"payload/{index}.dll",
                target: $"mod/{index}.dll"));
        var json = MinimalDocument(string.Join(",", actions));

        var result = ParseFromTempFile(json);

        AssertIssue(result, "$.actions", InstallScenarioContract.MaxActions.ToString());
    }

    [Fact]
    public void Parse_CopyFile_RequiresSourceTargetAndSafeBackupPolicy()
    {
        AssertIssue(
            ParseFromTempFile(MinimalDocument(CopyAction(source: null))),
            "$.actions[0].source",
            "Обязательное поле отсутствует");

        var actionWithoutSource = Action(
            actionId: "copy-1",
            operation: "copy_file",
            source: null,
            target: "mod/file.dll",
            backupPolicy: "if_exists");
        var badType = actionWithoutSource[..^1] + ",\"source\":123}";
        AssertIssue(
            ParseFromTempFile(MinimalDocument(badType)),
            "$.actions[0].source",
            "ожидается строка");

        AssertIssue(
            ParseFromTempFile(MinimalDocument(CopyAction(target: null))),
            "$.actions[0].target",
            "Обязательное поле отсутствует");

        AssertIssue(
            ParseFromTempFile(MinimalDocument(CopyAction(backupPolicy: null))),
            "$.actions[0].backup_policy",
            "Обязательное поле отсутствует");

        AssertIssue(
            ParseFromTempFile(MinimalDocument(CopyAction(backupPolicy: "required"))),
            "$.actions[0].backup_policy",
            "copy_file");

        AssertIssue(
            ParseFromTempFile(MinimalDocument(CopyAction(backupPolicy: "none"))),
            "$.actions[0].backup_policy",
            "Неизвестная политика резервного копирования");
    }

    [Fact]
    public void Parse_DeleteFile_AllowsNoSourceAndRequiresMandatoryBackup()
    {
        var valid = ParseFromTempFile(MinimalDocument(DeleteAction()));

        Assert.True(valid.Succeeded);
        Assert.Empty(valid.Issues);
        var action = Assert.Single(Assert.IsType<InstallScenario>(valid.Scenario).Actions);
        Assert.Equal(InstallScenarioOperation.DeleteFile, action.Operation);
        Assert.Null(action.SourcePath);
        Assert.Equal(InstallScenarioBackupPolicy.Required, action.BackupPolicy);

        AssertIssue(
            ParseFromTempFile(MinimalDocument(DeleteAction(source: "payload/old.pak"))),
            "$.actions[0].source",
            "недопустимо для операции delete_file");

        AssertIssue(
            ParseFromTempFile(MinimalDocument(DeleteAction(backupPolicy: "if_exists"))),
            "$.actions[0].backup_policy",
            "delete_file");

        AssertIssue(
            ParseFromTempFile(MinimalDocument(DeleteAction(backupPolicy: null))),
            "$.actions[0].backup_policy",
            "Обязательное поле отсутствует");

        AssertIssue(
            ParseFromTempFile(MinimalDocument(DeleteAction(backupPolicy: "none"))),
            "$.actions[0].backup_policy",
            "Неизвестная политика резервного копирования");
    }

    public static IEnumerable<object[]> UnsafeScenarioPaths()
    {
        yield return ["../evil.dll"];
        yield return ["/absolute/mod.dll"];
        yield return ["C:/Windows/system32/cmd.exe"];
        yield return ["payload\\file.dll"];
        yield return ["payload/file.dll:stream"];
        yield return ["payload/CON"];
        yield return ["payload/"];
    }

    [Theory]
    [MemberData(nameof(UnsafeScenarioPaths))]
    public void Parse_RejectsUnsafeArchiveAndTargetPaths(string unsafePath)
    {
        var badSource = ParseFromTempFile(
            MinimalDocument(CopyAction(source: unsafePath, target: "mod/file.dll")));
        AssertIssue(badSource, "$.actions[0].source", "Путь к файлу в архиве");

        var badTarget = ParseFromTempFile(
            MinimalDocument(CopyAction(source: "payload/file.dll", target: unsafePath)));
        AssertIssue(badTarget, "$.actions[0].target", "Целевой путь");
    }

    [Theory]
    [InlineData("Binaries/Win64/Mod.dll", "binaries/win64/mod.dll", "уже указан")]
    [InlineData("Binaries/Win64", "Binaries/Win64/dinput8.dll", "конфликтует")]
    [InlineData("Binaries/Win64/dinput8.dll", "Binaries/Win64", "конфликтует")]
    public void Parse_RejectsDuplicateOrConflictingTargetPaths(
        string firstTarget,
        string secondTarget,
        string expectedMessage)
    {
        var json = MinimalDocument(
            CopyAction(actionId: "first", source: "payload/first.dll", target: firstTarget)
            + ","
            + CopyAction(actionId: "second", source: "payload/second.dll", target: secondTarget));

        var result = ParseFromTempFile(json);

        Assert.False(result.Succeeded);
        Assert.Null(result.Scenario);
        Assert.Contains(
            result.Issues,
            issue => issue.Path == "$.actions[1].target"
                && issue.Message.Contains(expectedMessage, StringComparison.Ordinal));
    }

    [Fact]
    public void Parse_AcceptsDocumentExactlyAtOneMebibyteByteLimit()
    {
        var baseJson = MinimalDocument(CopyAction());
        var paddingLength = InstallScenarioContract.MaxDocumentBytes - Encoding.UTF8.GetByteCount(baseJson);
        var json = baseJson + new string(' ', paddingLength);

        Assert.Equal(InstallScenarioContract.MaxDocumentBytes, Encoding.UTF8.GetByteCount(json));

        var result = InstallScenarioParser.Parse(json);

        Assert.True(result.Succeeded, string.Join("; ", result.Issues.Select(issue => $"{issue.Path}: {issue.Message}")));
        Assert.Empty(result.Issues);
        var scenario = Assert.IsType<InstallScenario>(result.Scenario);
        Assert.Equal("scenario-1", scenario.ScenarioId);
        Assert.Single(scenario.Actions);
    }

    [Fact]
    public void Parse_RejectsDocumentOneByteAboveOneMebibyteLimitBeforeJsonParsing()
    {
        var baseJson = MinimalDocument(CopyAction());
        var paddingLength = InstallScenarioContract.MaxDocumentBytes - Encoding.UTF8.GetByteCount(baseJson) + 1;
        var json = baseJson + new string(' ', paddingLength);

        Assert.Equal(InstallScenarioContract.MaxDocumentBytes + 1, Encoding.UTF8.GetByteCount(json));

        var result = InstallScenarioParser.Parse(json);

        AssertIssue(result, "$", "1 МиБ");
        Assert.Contains(
            result.Issues,
            issue => issue.Message.Contains(
                InstallScenarioContract.MaxDocumentBytes.ToString(),
                StringComparison.Ordinal));
        Assert.DoesNotContain(
            result.Issues,
            issue => issue.Message.Contains("Некорректный JSON", StringComparison.Ordinal));
    }

    [Fact]
    public void Parse_RejectsOversizedMalformedJsonBySizeLimitBeforeJsonParsing()
    {
        var json = new string('x', InstallScenarioContract.MaxDocumentBytes + 1);

        var result = InstallScenarioParser.Parse(json);

        AssertIssue(result, "$", "1 МиБ");
        Assert.DoesNotContain(
            result.Issues,
            issue => issue.Message.Contains("Некорректный JSON", StringComparison.Ordinal));
    }

    [Fact]
    public void Parse_MeasuresDocumentLimitInUtf8BytesNotCharacters()
    {
        const string filler = "ж";
        var requiredCharacters = (InstallScenarioContract.MaxDocumentBytes / 2) + 1;
        var json = "{\"mod_id\":\"" + new string('ж', requiredCharacters) + "\"}";

        Assert.True(json.Length < InstallScenarioContract.MaxDocumentBytes);
        Assert.True(Encoding.UTF8.GetByteCount(json) > InstallScenarioContract.MaxDocumentBytes);

        var result = InstallScenarioParser.Parse(json);

        AssertIssue(result, "$", "1 МиБ");
        Assert.Equal(2, Encoding.UTF8.GetBytes(filler).Length);
    }

    private static InstallScenarioParseResult ParseFromTempFile(string json)
    {
        using var temp = new TemporaryDirectory();
        var path = temp.WriteText("scenario.json", json);
        return InstallScenarioParser.Parse(File.ReadAllText(path));
    }

    private static string MinimalDocument(
        string? actionsJson = null,
        string? scenarioId = "scenario-1",
        string? modId = "mod-1",
        string? modVersion = "1.0",
        string? schemaVersionJson = "1")
    {
        var parts = new List<string>();
        if (schemaVersionJson is not null)
        {
            parts.Add($"\"schema_version\":{schemaVersionJson}");
        }

        if (scenarioId is not null)
        {
            parts.Add($"\"scenario_id\":{JsonSerializer.Serialize(scenarioId)}");
        }

        if (modId is not null)
        {
            parts.Add($"\"mod_id\":{JsonSerializer.Serialize(modId)}");
        }

        if (modVersion is not null)
        {
            parts.Add($"\"mod_version\":{JsonSerializer.Serialize(modVersion)}");
        }

        if (actionsJson is not null)
        {
            parts.Add($"\"actions\":[{actionsJson}]");
        }

        return "{" + string.Join(",", parts) + "}";
    }

    private static string CopyAction(
        string? actionId = "copy-1",
        string? operation = "copy_file",
        string? source = "payload/file.dll",
        string? target = "mod/file.dll",
        string? backupPolicy = "if_exists")
    {
        return Action(actionId, operation, source, target, backupPolicy);
    }

    private static string DeleteAction(
        string? actionId = "delete-1",
        string? operation = "delete_file",
        string? source = null,
        string? target = "Content/Paks/old.pak",
        string? backupPolicy = "required")
    {
        return Action(actionId, operation, source, target, backupPolicy);
    }

    private static string Action(
        string? actionId,
        string? operation,
        string? source,
        string? target,
        string? backupPolicy)
    {
        var parts = new List<string>();
        if (actionId is not null)
        {
            parts.Add($"\"action_id\":{JsonSerializer.Serialize(actionId)}");
        }

        if (operation is not null)
        {
            parts.Add($"\"operation\":{JsonSerializer.Serialize(operation)}");
        }

        if (source is not null)
        {
            parts.Add($"\"source\":{JsonSerializer.Serialize(source)}");
        }

        if (target is not null)
        {
            parts.Add($"\"target\":{JsonSerializer.Serialize(target)}");
        }

        if (backupPolicy is not null)
        {
            parts.Add($"\"backup_policy\":{JsonSerializer.Serialize(backupPolicy)}");
        }

        return "{" + string.Join(",", parts) + "}";
    }

    private static void AssertIssue(
        InstallScenarioParseResult result,
        string expectedPath,
        string expectedMessageFragment)
    {
        Assert.False(result.Succeeded);
        Assert.Null(result.Scenario);
        Assert.Contains(
            result.Issues,
            issue => issue.Path == expectedPath
                && issue.Message.Contains(expectedMessageFragment, StringComparison.Ordinal));
    }
}

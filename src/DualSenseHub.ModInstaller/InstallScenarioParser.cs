using System.Text;
using System.Text.Json;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModInstaller;

/// <summary>
/// Strict parser and validator for declarative installation scenarios.
/// The parser only reads JSON data and never accesses the archive, game directory, or processes.
/// </summary>
public static class InstallScenarioParser
{
    private static readonly HashSet<string> RootFields = new(StringComparer.Ordinal)
    {
        "schema_version", "scenario_id", "mod_id", "mod_version", "actions"
    };

    private static readonly HashSet<string> ActionFields = new(StringComparer.Ordinal)
    {
        "action_id", "operation", "source", "target", "backup_policy"
    };

    public static InstallScenarioParseResult Parse(string? json)
    {
        var issues = new List<InstallScenarioValidationIssue>();
        if (!string.IsNullOrEmpty(json)
            && Encoding.UTF8.GetByteCount(json) > InstallScenarioContract.MaxDocumentBytes)
        {
            issues.Add(new InstallScenarioValidationIssue(
                "$",
                $"Размер JSON-документа превышает 1 МиБ ({InstallScenarioContract.MaxDocumentBytes} байт)."));
            return new InstallScenarioParseResult(false, null, issues);
        }

        InstallScenario? scenario;
        try
        {
            scenario = ParseCore(json, issues);
        }
        catch (InvalidOperationException exception)
        {
            issues.Add(new InstallScenarioValidationIssue(
                "$",
                $"Некорректные строковые данные JSON: {exception.Message}"));
            scenario = null;
        }

        var succeeded = issues.Count == 0 && scenario is not null;
        return new InstallScenarioParseResult(
            succeeded,
            succeeded ? scenario : null,
            issues);
    }

    private static InstallScenario? ParseCore(string? json, List<InstallScenarioValidationIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            issues.Add(new InstallScenarioValidationIssue("$", "JSON-документ пуст."));
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow
            });
        }
        catch (JsonException exception)
        {
            issues.Add(new InstallScenarioValidationIssue("$", $"Некорректный JSON: {exception.Message}"));
            return null;
        }
        catch (ArgumentException exception)
        {
            issues.Add(new InstallScenarioValidationIssue(
                "$",
                $"Некорректные строковые данные JSON: {exception.Message}"));
            return null;
        }

        using (document)
        {
            return ParseDocument(document.RootElement, issues);
        }
    }

    private static InstallScenario? ParseDocument(JsonElement root, List<InstallScenarioValidationIssue> issues)
    {
        if (!TryReadProperties(root, "$", RootFields, issues, out var properties))
        {
            return null;
        }

        var schemaVersion = ReadRequiredInt(properties, "schema_version", "$.schema_version", issues);
        if (schemaVersion is null)
        {
            return null;
        }

        if (schemaVersion != InstallScenarioContract.SupportedSchemaVersion)
        {
            AddIssue(
                issues,
                "$.schema_version",
                $"Неподдерживаемая версия схемы: {schemaVersion}. Поддерживается версия {InstallScenarioContract.SupportedSchemaVersion}.");
            return null;
        }

        var scenarioId = ReadRequiredIdentifier(properties, "scenario_id", "$.scenario_id", issues);
        var modId = ReadRequiredText(
            properties,
            "mod_id",
            "$.mod_id",
            InstallScenarioContract.MaxModIdLength,
            issues);
        var modVersion = ReadRequiredText(
            properties,
            "mod_version",
            "$.mod_version",
            InstallScenarioContract.MaxModVersionLength,
            issues);
        var actions = ParseActions(properties, issues);

        if (issues.Count > 0 || scenarioId is null || modId is null || modVersion is null || actions is null)
        {
            return null;
        }

        var scenario = new InstallScenario(
            schemaVersion.Value,
            scenarioId,
            modId,
            modVersion,
            actions.AsReadOnly());
        var modelValidation = ValidateModel(scenario);
        if (!modelValidation.Succeeded)
        {
            issues.AddRange(modelValidation.Issues);
            return null;
        }

        return scenario;
    }

    /// <summary>
    /// Revalidates an already constructed scenario model with the same semantic rules as JSON parsing.
    /// Executors and staging must call this because models can be constructed without the parser.
    /// Repeated <c>source</c> paths across <c>copy_file</c> actions are allowed.
    /// </summary>
    public static InstallScenarioParseResult ValidateModel(InstallScenario? scenario)
    {
        var issues = new List<InstallScenarioValidationIssue>();
        if (scenario is null)
        {
            AddIssue(issues, "$", "Сценарий отсутствует.");
            return new InstallScenarioParseResult(false, null, issues);
        }

        if (scenario.SchemaVersion != InstallScenarioContract.SupportedSchemaVersion)
        {
            AddIssue(
                issues,
                "$.schema_version",
                $"Неподдерживаемая версия схемы: {scenario.SchemaVersion}. Поддерживается версия {InstallScenarioContract.SupportedSchemaVersion}.");
        }

        ValidateIdentifierValue(scenario.ScenarioId, "$.scenario_id", issues);
        ValidateRequiredTextValue(scenario.ModId, InstallScenarioContract.MaxModIdLength, "$.mod_id", issues);
        ValidateRequiredTextValue(scenario.ModVersion, InstallScenarioContract.MaxModVersionLength, "$.mod_version", issues);

        if (scenario.Actions is null)
        {
            AddIssue(issues, "$.actions", "Список действий отсутствует.");
            return new InstallScenarioParseResult(false, null, issues);
        }

        if (scenario.Actions.Count == 0)
        {
            AddIssue(issues, "$.actions", "Список действий не должен быть пустым.");
            return new InstallScenarioParseResult(false, null, issues);
        }

        if (scenario.Actions.Count > InstallScenarioContract.MaxActions)
        {
            AddIssue(
                issues,
                "$.actions",
                $"Количество действий не должно превышать {InstallScenarioContract.MaxActions}.");
            return new InstallScenarioParseResult(false, null, issues);
        }

        var seenActionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var registeredTargets = new List<(string Target, string ActionId)>();
        for (var index = 0; index < scenario.Actions.Count; index++)
        {
            var action = scenario.Actions[index];
            var path = $"$.actions[{index}]";
            if (action is null)
            {
                AddIssue(issues, path, "Действие не должно быть пустым.");
                continue;
            }

            if (ValidateIdentifierValue(action.ActionId, $"{path}.action_id", issues) is not null
                && !seenActionIds.Add(action.ActionId))
            {
                AddIssue(
                    issues,
                    $"{path}.action_id",
                    $"Идентификатор действия \"{action.ActionId}\" уже указан в сценарии.");
            }

            var operationValid = action.Operation is InstallScenarioOperation.CopyFile
                or InstallScenarioOperation.DeleteFile;
            if (!operationValid)
            {
                AddIssue(
                    issues,
                    $"{path}.operation",
                    "Операция действия не входит в allowlist copy_file/delete_file.");
            }

            if (!InstallScenarioPathRules.TryValidateRelativePath(
                    action.TargetPath,
                    out var normalizedTarget,
                    out var targetError))
            {
                AddIssue(issues, $"{path}.target", $"Целевой путь: {targetError}");
            }
            else
            {
                TryRegisterTarget(
                    normalizedTarget,
                    action.ActionId,
                    $"{path}.target",
                    registeredTargets,
                    issues);
            }

            if (operationValid)
            {
                var expectedBackup = action.Operation == InstallScenarioOperation.CopyFile
                    ? InstallScenarioBackupPolicy.IfExists
                    : InstallScenarioBackupPolicy.Required;
                if (action.BackupPolicy != expectedBackup)
                {
                    AddIssue(
                        issues,
                        $"{path}.backup_policy",
                        action.Operation == InstallScenarioOperation.CopyFile
                            ? "Для операции copy_file требуется backup_policy = if_exists."
                            : "Для операции delete_file требуется backup_policy = required.");
                }
            }
            else if (action.BackupPolicy is not (InstallScenarioBackupPolicy.IfExists
                or InstallScenarioBackupPolicy.Required))
            {
                AddIssue(
                    issues,
                    $"{path}.backup_policy",
                    "Неизвестная политика резервного копирования.");
            }

            if (action.Operation == InstallScenarioOperation.CopyFile)
            {
                if (!InstallScenarioPathRules.TryValidateRelativePath(
                        action.SourcePath,
                        out _,
                        out var sourceError))
                {
                    AddIssue(issues, $"{path}.source", $"Путь к файлу в архиве: {sourceError}");
                }
            }
            else if (action.Operation == InstallScenarioOperation.DeleteFile)
            {
                if (action.SourcePath is not null)
                {
                    AddIssue(issues, $"{path}.source", "Поле source недопустимо для операции delete_file.");
                }
            }
            else if (action.SourcePath is not null
                     && !InstallScenarioPathRules.TryValidateRelativePath(
                         action.SourcePath,
                         out _,
                         out var sourceError))
            {
                AddIssue(issues, $"{path}.source", $"Путь к файлу в архиве: {sourceError}");
            }
        }

        var succeeded = issues.Count == 0;
        return new InstallScenarioParseResult(succeeded, succeeded ? scenario : null, issues);
    }

    private static List<InstallScenarioAction>? ParseActions(
        Dictionary<string, JsonElement> properties,
        List<InstallScenarioValidationIssue> issues)
    {
        if (!properties.TryGetValue("actions", out var actionsElement))
        {
            AddIssue(issues, "$.actions", "Обязательное поле отсутствует.");
            return null;
        }

        if (actionsElement.ValueKind != JsonValueKind.Array)
        {
            AddIssue(issues, "$.actions", "Ожидается массив действий.");
            return null;
        }

        var count = actionsElement.GetArrayLength();
        if (count == 0)
        {
            AddIssue(issues, "$.actions", "Список действий не должен быть пустым.");
            return null;
        }

        if (count > InstallScenarioContract.MaxActions)
        {
            AddIssue(
                issues,
                "$.actions",
                $"Количество действий не должно превышать {InstallScenarioContract.MaxActions}.");
            return null;
        }

        var actions = new List<InstallScenarioAction>();
        var index = 0;
        foreach (var actionElement in actionsElement.EnumerateArray())
        {
            var action = ParseAction(actionElement, $"$.actions[{index}]", issues);
            if (action is not null)
            {
                actions.Add(action);
            }

            index++;
        }

        return actions;
    }

    private static InstallScenarioAction? ParseAction(
        JsonElement element,
        string path,
        List<InstallScenarioValidationIssue> issues)
    {
        if (!TryReadProperties(element, path, ActionFields, issues, out var properties))
        {
            return null;
        }

        var actionId = ReadRequiredIdentifier(properties, "action_id", $"{path}.action_id", issues);

        var operationText = ReadRequiredToken(properties, "operation", $"{path}.operation", issues);
        InstallScenarioOperation? operation = null;
        if (operationText is not null)
        {
            operation = operationText switch
            {
                InstallScenarioContract.CopyFileOperation => InstallScenarioOperation.CopyFile,
                InstallScenarioContract.DeleteFileOperation => InstallScenarioOperation.DeleteFile,
                _ => null
            };
            if (operation is null)
            {
                AddIssue(
                    issues,
                    $"{path}.operation",
                    $"Неизвестная операция: \"{operationText}\". Допустимые операции: {string.Join(", ", InstallScenarioContract.SupportedOperations)}.");
            }
        }

        var target = ReadRequiredPath(properties, "target", $"{path}.target", "Целевой путь", issues);

        string? source = null;
        if (operation == InstallScenarioOperation.CopyFile)
        {
            source = ReadRequiredPath(
                properties,
                "source",
                $"{path}.source",
                "Путь к файлу в архиве",
                issues);
        }
        else if (operation == InstallScenarioOperation.DeleteFile)
        {
            if (properties.ContainsKey("source"))
            {
                AddIssue(
                    issues,
                    $"{path}.source",
                    "Поле source недопустимо для операции delete_file.");
            }
        }
        else if (properties.ContainsKey("source"))
        {
            // Still validate the path shape for unknown operations so malformed scenarios get a complete report.
            ReadRequiredPath(properties, "source", $"{path}.source", "Путь к файлу в архиве", issues);
        }

        var backupText = ReadRequiredToken(properties, "backup_policy", $"{path}.backup_policy", issues);
        InstallScenarioBackupPolicy? backupPolicy = null;
        if (backupText is not null)
        {
            backupPolicy = backupText switch
            {
                InstallScenarioContract.BackupIfExistsPolicy => InstallScenarioBackupPolicy.IfExists,
                InstallScenarioContract.BackupRequiredPolicy => InstallScenarioBackupPolicy.Required,
                _ => null
            };
            if (backupPolicy is null)
            {
                AddIssue(
                    issues,
                    $"{path}.backup_policy",
                    $"Неизвестная политика резервного копирования: \"{backupText}\". Допустимые значения: {string.Join(", ", InstallScenarioContract.SupportedBackupPolicies)}.");
            }
        }

        if (actionId is null
            || operation is null
            || target is null
            || backupPolicy is null
            || (operation == InstallScenarioOperation.CopyFile && source is null))
        {
            return null;
        }

        return new InstallScenarioAction(
            actionId,
            operation.Value,
            source,
            target,
            backupPolicy.Value);
    }

    private static bool TryRegisterTarget(
        string target,
        string? actionId,
        string path,
        List<(string Target, string ActionId)> registeredTargets,
        List<InstallScenarioValidationIssue> issues)
    {
        var actionLabel = actionId ?? "(без корректного action_id)";
        foreach (var existing in registeredTargets)
        {
            if (string.Equals(existing.Target, target, StringComparison.OrdinalIgnoreCase))
            {
                AddIssue(
                    issues,
                    path,
                    $"Целевой путь \"{target}\" уже указан в действии \"{existing.ActionId}\".");
                return false;
            }
        }

        foreach (var existing in registeredTargets)
        {
            if (IsAncestorOrDescendant(target, existing.Target))
            {
                AddIssue(
                    issues,
                    path,
                    $"Целевой путь \"{target}\" конфликтует с файлом \"{existing.Target}\" из действия \"{existing.ActionId}\": файл и папка не могут иметь один и тот же путь.");
                return false;
            }
        }

        registeredTargets.Add((target, actionLabel));
        return true;
    }

    private static bool IsAncestorOrDescendant(string left, string right)
    {
        return left.StartsWith(right + "/", StringComparison.OrdinalIgnoreCase)
            || right.StartsWith(left + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadRequiredPath(
        Dictionary<string, JsonElement> properties,
        string key,
        string path,
        string description,
        List<InstallScenarioValidationIssue> issues)
    {
        if (!properties.TryGetValue(key, out var element))
        {
            AddIssue(issues, path, "Обязательное поле отсутствует.");
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            AddIssue(issues, path, $"{description}: ожидается строка с относительным путём.");
            return null;
        }

        var raw = element.GetString();
        if (!InstallScenarioPathRules.TryValidateRelativePath(raw, out var normalized, out var error))
        {
            AddIssue(issues, path, $"{description}: {error}");
            return null;
        }

        return normalized;
    }

    private static string? ReadRequiredIdentifier(
        Dictionary<string, JsonElement> properties,
        string key,
        string path,
        List<InstallScenarioValidationIssue> issues)
    {
        if (!properties.TryGetValue(key, out var element))
        {
            AddIssue(issues, path, "Обязательное поле отсутствует.");
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            AddIssue(issues, path, "Ожидается строка-идентификатор.");
            return null;
        }

        return ValidateIdentifierValue(element.GetString(), path, issues);
    }

    private static string? ValidateIdentifierValue(
        string? value,
        string path,
        List<InstallScenarioValidationIssue> issues)
    {
        if (string.IsNullOrEmpty(value))
        {
            AddIssue(issues, path, "Значение не должно быть пустым.");
            return null;
        }

        if (value.Length > InstallScenarioContract.MaxIdentifierLength)
        {
            AddIssue(
                issues,
                path,
                $"Длина идентификатора не должна превышать {InstallScenarioContract.MaxIdentifierLength} символов.");
            return null;
        }

        if (!IsValidIdentifier(value))
        {
            AddIssue(
                issues,
                path,
                "Идентификатор должен состоять из ASCII-букв, цифр, '.', '_' или '-' и начинаться с буквы или цифры.");
            return null;
        }

        return value;
    }

    private static bool IsValidIdentifier(string value)
    {
        if (!IsAsciiLetterOrDigit(value[0]))
        {
            return false;
        }

        for (var index = 1; index < value.Length; index++)
        {
            var character = value[index];
            if (!IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAsciiLetterOrDigit(char character)
    {
        return character is >= 'A' and <= 'Z'
            or >= 'a' and <= 'z'
            or >= '0' and <= '9';
    }

    private static string? ReadRequiredText(
        Dictionary<string, JsonElement> properties,
        string key,
        string path,
        int maxLength,
        List<InstallScenarioValidationIssue> issues)
    {
        if (!properties.TryGetValue(key, out var element))
        {
            AddIssue(issues, path, "Обязательное поле отсутствует.");
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            AddIssue(issues, path, "Ожидается строка.");
            return null;
        }

        return ValidateRequiredTextValue(element.GetString(), maxLength, path, issues);
    }

    private static string? ValidateRequiredTextValue(
        string? raw,
        int maxLength,
        string path,
        List<InstallScenarioValidationIssue> issues)
    {
        raw ??= string.Empty;
        if (raw.Any(char.IsControl))
        {
            AddIssue(issues, path, "Строка не должна содержать управляющие символы.");
            return null;
        }

        var value = raw.Trim();
        if (value.Length == 0)
        {
            AddIssue(issues, path, "Значение не должно быть пустым.");
            return null;
        }

        if (value.Length > maxLength)
        {
            AddIssue(issues, path, $"Длина значения не должна превышать {maxLength} символов.");
            return null;
        }

        return value;
    }

    private static string? ReadRequiredToken(
        Dictionary<string, JsonElement> properties,
        string key,
        string path,
        List<InstallScenarioValidationIssue> issues)
    {
        if (!properties.TryGetValue(key, out var element))
        {
            AddIssue(issues, path, "Обязательное поле отсутствует.");
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            AddIssue(issues, path, "Ожидается строка.");
            return null;
        }

        var value = element.GetString();
        if (string.IsNullOrWhiteSpace(value))
        {
            AddIssue(issues, path, "Значение не должно быть пустым.");
            return null;
        }

        if (value.Any(char.IsControl))
        {
            AddIssue(issues, path, "Строка не должна содержать управляющие символы.");
            return null;
        }

        return value;
    }

    private static int? ReadRequiredInt(
        Dictionary<string, JsonElement> properties,
        string key,
        string path,
        List<InstallScenarioValidationIssue> issues)
    {
        if (!properties.TryGetValue(key, out var element))
        {
            AddIssue(issues, path, "Обязательное поле отсутствует.");
            return null;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
        {
            AddIssue(issues, path, "Ожидается целое число.");
            return null;
        }

        return value;
    }

    private static bool TryReadProperties(
        JsonElement element,
        string path,
        IReadOnlySet<string> allowedFields,
        List<InstallScenarioValidationIssue> issues,
        out Dictionary<string, JsonElement> properties)
    {
        properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (element.ValueKind != JsonValueKind.Object)
        {
            AddIssue(issues, path, "Ожидается JSON-объект.");
            return false;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (properties.ContainsKey(property.Name))
            {
                AddIssue(issues, $"{path}.{property.Name}", "Поле указано повторно.");
                continue;
            }

            if (!allowedFields.Contains(property.Name))
            {
                AddIssue(
                    issues,
                    $"{path}.{property.Name}",
                    $"Неизвестное поле схемы: \"{property.Name}\".");
                continue;
            }

            properties.Add(property.Name, property.Value);
        }

        return true;
    }

    private static void AddIssue(
        List<InstallScenarioValidationIssue> issues,
        string path,
        string message)
    {
        issues.Add(new InstallScenarioValidationIssue(path, message));
    }
}

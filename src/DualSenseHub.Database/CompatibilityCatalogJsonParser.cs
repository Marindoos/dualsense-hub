using System.Globalization;
using System.Text;
using System.Text.Json;
using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using DualSenseHub.Core.Validation;

namespace DualSenseHub.Database;

internal sealed record ParsedCompatibilityCatalog(
    int SchemaVersion,
    string DatabaseVersion,
    DateTimeOffset UpdatedAt,
    bool UpdatedAtIsDateOnly,
    IReadOnlyList<CompatibilityEntry> Entries);

internal sealed class CompatibilityCatalogJsonParser
{
    public const int FirstSupportedSchemaVersion = 1;
    public const int LatestSupportedSchemaVersion = 2;

    private const int MaxGameNameLength = 256;
    private const int MaxDatabaseVersionLength = 128;

    private static readonly HashSet<string> RootFields = new(StringComparer.Ordinal)
    {
        "schema_version", "database_version", "updated_at", "games"
    };

    private static readonly HashSet<string> GameFields = new(StringComparer.Ordinal)
    {
        "steam_app_id", "name", "compatibility"
    };

    private static readonly HashSet<string> CompatibilityFields = new(StringComparer.Ordinal)
    {
        "type", "support_status", "trust_status", "limitations", "features", "sources", "mods", "compatibility_confirmed"
    };

    private static readonly HashSet<string> SourceFields = new(StringComparer.Ordinal)
    {
        "source", "url", "identifier", "retrieved_at"
    };

    private static readonly HashSet<string> ModFields = new(StringComparer.Ordinal)
    {
        "id", "name", "description", "category", "source_url", "download_url", "version",
        "supported_game_versions", "author", "updated_at", "trust_status", "install_instructions",
        "uninstall_instructions", "limitations", "known_conflicts", "expected_sha256", "features", "versions",
        "compatibility_confirmed", "installation_verified"
    };

    private static readonly HashSet<string> ModFieldsV2 = new(ModFields, StringComparer.Ordinal)
    {
        "install_scenarios"
    };

    private static readonly HashSet<string> ModVersionFields = new(StringComparer.Ordinal)
    {
        "version", "download_url", "supported_game_versions", "updated_at", "expected_sha256"
    };

    private static readonly IReadOnlyDictionary<string, CompatibilityCategory> CategoryMap =
        new Dictionary<string, CompatibilityCategory>(StringComparer.Ordinal)
        {
            ["native"] = CompatibilityCategory.Native,
            ["native_mod"] = CompatibilityCategory.NativeMod,
            ["icon_mod"] = CompatibilityCategory.IconMod,
            ["adaptive_triggers"] = CompatibilityCategory.AdaptiveTriggers,
            ["haptic_feedback"] = CompatibilityCategory.HapticFeedback,
            ["controller_speaker"] = CompatibilityCategory.ControllerSpeaker,
            ["gyroscope"] = CompatibilityCategory.Gyroscope,
            ["steam_input"] = CompatibilityCategory.SteamInput,
            ["ds4windows"] = CompatibilityCategory.Ds4Windows
        };

    private static readonly IReadOnlyDictionary<string, CompatibilitySupportStatus> SupportStatusMap =
        new Dictionary<string, CompatibilitySupportStatus>(StringComparer.Ordinal)
        {
            ["fully_supported"] = CompatibilitySupportStatus.FullySupported,
            ["partially_supported"] = CompatibilitySupportStatus.PartiallySupported,
            ["not_supported"] = CompatibilitySupportStatus.NotSupported,
            ["unknown"] = CompatibilitySupportStatus.Unknown
        };

    private static readonly IReadOnlyDictionary<string, CompatibilityTrustStatus> TrustStatusMap =
        new Dictionary<string, CompatibilityTrustStatus>(StringComparer.Ordinal)
        {
            ["verified"] = CompatibilityTrustStatus.Verified,
            ["known"] = CompatibilityTrustStatus.Known,
            ["unverified"] = CompatibilityTrustStatus.Unverified
        };

    private static readonly IReadOnlyDictionary<string, DualSenseFeature> FeatureMap =
        new Dictionary<string, DualSenseFeature>(StringComparer.Ordinal)
        {
            ["playstation_icons"] = DualSenseFeature.PlayStationIcons,
            ["adaptive_triggers"] = DualSenseFeature.AdaptiveTriggers,
            ["haptic_feedback"] = DualSenseFeature.HapticFeedback,
            ["controller_speaker"] = DualSenseFeature.ControllerSpeaker,
            ["gyroscope"] = DualSenseFeature.Gyroscope
        };

    private readonly List<CompatibilityValidationIssue> _issues;
    private readonly bool _validateImportPolicy;
    private readonly IInstallScenarioValidator _scenarioValidator;
    private readonly HashSet<int> _gameAppIds = [];
    private readonly HashSet<string> _modIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _scenarioIds = new(StringComparer.Ordinal);
    private readonly HashSet<(string ModId, string ModVersion)> _scenarioBindings = [];
    private int _schemaVersion;

    private CompatibilityCatalogJsonParser(
        List<CompatibilityValidationIssue> issues,
        bool validateImportPolicy,
        IInstallScenarioValidator scenarioValidator)
    {
        _issues = issues;
        _validateImportPolicy = validateImportPolicy;
        _scenarioValidator = scenarioValidator;
    }

    public static ParsedCompatibilityCatalog? Parse(
        string? json,
        IInstallScenarioValidator scenarioValidator,
        List<CompatibilityValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(scenarioValidator);
        return ParseCore(
            json,
            scenarioValidator,
            issues,
            validateImportPolicy: true,
            maxDocumentBytes: CompatibilityCatalogContract.MaxImportDocumentBytes);
    }

    /// <summary>
    /// Parses an already stored catalog payload during rollback. Structural JSON/schema checks stay strict,
    /// but validation-policy rules and the new-import document size limit are not re-applied, so a catalog
    /// accepted by an earlier app version remains restorable after its SHA-256 has been verified.
    /// </summary>
    public static ParsedCompatibilityCatalog? ParseStoredPayload(
        string? json,
        IInstallScenarioValidator scenarioValidator,
        List<CompatibilityValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(scenarioValidator);
        return ParseCore(
            json,
            scenarioValidator,
            issues,
            validateImportPolicy: false,
            maxDocumentBytes: null);
    }

    private static ParsedCompatibilityCatalog? ParseCore(
        string? json,
        IInstallScenarioValidator scenarioValidator,
        List<CompatibilityValidationIssue> issues,
        bool validateImportPolicy,
        int? maxDocumentBytes)
    {
        if (maxDocumentBytes is not null
            && !string.IsNullOrEmpty(json)
            && Encoding.UTF8.GetByteCount(json) > maxDocumentBytes.Value)
        {
            var maxMiB = maxDocumentBytes.Value / (1024 * 1024);
            issues.Add(new CompatibilityValidationIssue(
                "$",
                $"Размер JSON-документа каталога превышает {maxMiB} МиБ ({maxDocumentBytes.Value} байт)."));
            return null;
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            issues.Add(new CompatibilityValidationIssue("$", "JSON-документ пуст."));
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
            issues.Add(new CompatibilityValidationIssue("$", $"Некорректный JSON: {exception.Message}"));
            return null;
        }
        catch (ArgumentException exception)
        {
            issues.Add(new CompatibilityValidationIssue(
                "$",
                $"Некорректные строковые данные JSON: {exception.Message}"));
            return null;
        }

        using (document)
        {
            var parser = new CompatibilityCatalogJsonParser(issues, validateImportPolicy, scenarioValidator);
            try
            {
                var result = parser.ParseDocument(document.RootElement);
                return issues.Count == 0 ? result : null;
            }
            catch (InvalidOperationException exception)
            {
                issues.Add(new CompatibilityValidationIssue(
                    "$",
                    $"Некорректные строковые данные JSON: {exception.Message}"));
                return null;
            }
        }
    }

    private ParsedCompatibilityCatalog? ParseDocument(JsonElement root)
    {
        if (!TryReadProperties(root, "$", RootFields, out var properties))
        {
            return null;
        }

        var schemaVersion = ReadRequiredInt(properties, "schema_version", "$.schema_version");
        if (schemaVersion is null)
        {
            return null;
        }

        if (schemaVersion < FirstSupportedSchemaVersion || schemaVersion > LatestSupportedSchemaVersion)
        {
            AddIssue(
                "$.schema_version",
                $"Неподдерживаемая версия схемы: {schemaVersion}. Поддерживаются версии {FirstSupportedSchemaVersion}-{LatestSupportedSchemaVersion}.");
            return null;
        }

        _schemaVersion = schemaVersion.Value;
        var databaseVersion = ReadRequiredString(
            properties, "database_version", "$.database_version", MaxDatabaseVersionLength);
        var updatedAt = ReadRequiredDateTimeOffset(properties, "updated_at", "$.updated_at");
        var entries = new List<CompatibilityEntry>();

        if (!properties.TryGetValue("games", out var gamesElement))
        {
            AddIssue("$.games", "Обязательное поле отсутствует.");
        }
        else if (gamesElement.ValueKind != JsonValueKind.Array)
        {
            AddIssue("$.games", "Ожидается массив.");
        }
        else
        {
            var gameIndex = 0;
            foreach (var gameElement in gamesElement.EnumerateArray())
            {
                ParseGame(gameElement, $"$.games[{gameIndex}]", entries);
                gameIndex++;
            }
        }

        if (_issues.Count > 0 || databaseVersion is null || updatedAt is null)
        {
            return null;
        }

        return new ParsedCompatibilityCatalog(
            schemaVersion.Value,
            databaseVersion,
            updatedAt.Value.Value,
            updatedAt.Value.IsDateOnly,
            entries);
    }

    private void ParseGame(JsonElement element, string path, List<CompatibilityEntry> entries)
    {
        if (!TryReadProperties(element, path, GameFields, out var properties))
        {
            return;
        }

        var appId = ReadRequiredInt(properties, "steam_app_id", $"{path}.steam_app_id");
        if (appId is not null && appId <= 0)
        {
            AddIssue($"{path}.steam_app_id", "Steam AppID должен быть положительным целым числом.");
            appId = null;
        }
        else if (appId is not null && !_gameAppIds.Add(appId.Value))
        {
            AddIssue($"{path}.steam_app_id", $"Игра с Steam AppID {appId} уже указана в документе.");
        }

        var name = ReadRequiredString(properties, "name", $"{path}.name", MaxGameNameLength);

        if (!properties.TryGetValue("compatibility", out var compatibilityElement))
        {
            AddIssue($"{path}.compatibility", "Обязательное поле отсутствует.");
            return;
        }

        if (compatibilityElement.ValueKind != JsonValueKind.Array)
        {
            AddIssue($"{path}.compatibility", "Ожидается массив.");
            return;
        }

        if (appId is null || name is null)
        {
            return;
        }

        var compatibilityIndex = 0;
        foreach (var compatibilityElementItem in compatibilityElement.EnumerateArray())
        {
            var entry = ParseCompatibility(
                compatibilityElementItem,
                $"{path}.compatibility[{compatibilityIndex}]",
                appId.Value,
                name);
            if (entry is not null)
            {
                entries.Add(entry);
            }

            compatibilityIndex++;
        }
    }

    private CompatibilityEntry? ParseCompatibility(JsonElement element, string path, int appId, string gameName)
    {
        if (!TryReadProperties(element, path, CompatibilityFields, out var properties))
        {
            return null;
        }

        var category = ReadRequiredMappedValue(
            properties, "type", $"{path}.type", CategoryMap, "категории");
        var supportStatus = ReadRequiredMappedValue(
            properties, "support_status", $"{path}.support_status", SupportStatusMap, "статуса поддержки");
        var trustStatus = ReadRequiredMappedValue(
            properties, "trust_status", $"{path}.trust_status", TrustStatusMap, "статуса проверки");
        var limitations = ReadOptionalString(properties, "limitations", $"{path}.limitations");
        var features = ParseCompatibilityFeatures(properties, $"{path}.features");
        var sources = ParseSources(properties, $"{path}.sources");
        var compatibilityConfirmed = ReadOptionalBoolean(
            properties, "compatibility_confirmed", $"{path}.compatibility_confirmed");

        if (!properties.TryGetValue("mods", out var modsElement))
        {
            modsElement = default;
        }

        var mods = modsElement.ValueKind == JsonValueKind.Undefined
            ? []
            : ParseMods(modsElement, $"{path}.mods", appId);

        if (_validateImportPolicy && trustStatus == CompatibilityTrustStatus.Verified)
        {
            if (compatibilityConfirmed != true)
            {
                AddIssue(
                    $"{path}.compatibility_confirmed",
                    "Для статуса verified требуется явное подтверждение автора: compatibility_confirmed = true.");
            }

            if (supportStatus == CompatibilitySupportStatus.Unknown)
            {
                AddIssue(
                    $"{path}.support_status",
                    "Для статуса verified совместимость должна быть подтверждена: support_status не может быть unknown.");
            }

            if (string.IsNullOrWhiteSpace(limitations))
            {
                AddIssue(
                    $"{path}.limitations",
                    "Для статуса verified должны быть указаны известные ограничения.");
            }
        }

        if (category is null || supportStatus is null || trustStatus is null)
        {
            return null;
        }

        if (!_validateImportPolicy
            && trustStatus == CompatibilityTrustStatus.Verified
            && !MeetsVerifiedEntryRequirements(supportStatus.Value, limitations, sources, compatibilityConfirmed))
        {
            // A legacy stored payload may predate explicit author confirmations or source URL checks.
            // Restoring such a record as Verified would contradict SPEC §6, so it is downgraded on rollback.
            trustStatus = CompatibilityTrustStatus.Unverified;
        }

        return new CompatibilityEntry
        {
            SteamAppId = appId,
            GameName = gameName,
            Category = category.Value,
            SupportStatus = supportStatus.Value,
            TrustStatus = trustStatus.Value,
            Limitations = limitations,
            Features = features,
            Sources = sources,
            Mods = mods
        };
    }

    private List<CompatibilityFeature> ParseCompatibilityFeatures(
        Dictionary<string, JsonElement> properties,
        string path)
    {
        if (!properties.TryGetValue("features", out var featuresElement))
        {
            AddIssue(path, "Обязательное поле отсутствует.");
            return [];
        }

        var parsed = ParseFeatureObject(featuresElement, path);
        return parsed
            .Select(item => new CompatibilityFeature { Feature = item.Feature, Value = item.Value })
            .ToList();
    }

    private List<SourceEvidence> ParseSources(Dictionary<string, JsonElement> properties, string path)
    {
        if (!properties.TryGetValue("sources", out var sourcesElement))
        {
            AddIssue(path, "Обязательное поле отсутствует.");
            return [];
        }

        if (sourcesElement.ValueKind != JsonValueKind.Array)
        {
            AddIssue(path, "Ожидается массив источников.");
            return [];
        }

        var sources = new List<SourceEvidence>();
        var index = 0;
        foreach (var sourceElement in sourcesElement.EnumerateArray())
        {
            var sourcePath = $"{path}[{index}]";
            if (TryReadProperties(sourceElement, sourcePath, SourceFields, out var sourceProperties))
            {
                var source = ReadRequiredString(sourceProperties, "source", $"{sourcePath}.source", 512);
                var url = ReadOptionalUrl(sourceProperties, "url", $"{sourcePath}.url");
                var identifier = ReadOptionalString(sourceProperties, "identifier", $"{sourcePath}.identifier", 256);
                var retrievedAt = ReadOptionalDateTimeOffset(
                    sourceProperties, "retrieved_at", $"{sourcePath}.retrieved_at");
                if (_validateImportPolicy && source is not null && url is null && identifier is null)
                {
                    AddIssue(
                        sourcePath,
                        "Источник должен содержать URL или идентификатор, подтверждающий сведения.");
                    continue;
                }

                if (source is not null)
                {
                    sources.Add(new SourceEvidence
                    {
                        Source = source,
                        Url = url,
                        Identifier = identifier,
                        RetrievedAt = retrievedAt
                    });
                }
            }

            index++;
        }

        if (sourcesElement.GetArrayLength() == 0)
        {
            AddIssue(path, "У утверждения совместимости должен быть хотя бы один источник.");
        }

        return sources;
    }

    private List<Mod> ParseMods(JsonElement element, string path, int appId)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            AddIssue(path, "Ожидается массив.");
            return [];
        }

        var mods = new List<Mod>();
        var index = 0;
        foreach (var modElement in element.EnumerateArray())
        {
            var mod = ParseMod(modElement, $"{path}[{index}]", appId);
            if (mod is not null)
            {
                mods.Add(mod);
            }

            index++;
        }

        return mods;
    }

    private Mod? ParseMod(JsonElement element, string path, int appId)
    {
        var allowedFields = _schemaVersion >= 2 ? ModFieldsV2 : ModFields;
        if (!TryReadProperties(element, path, allowedFields, out var properties))
        {
            return null;
        }

        var id = ReadRequiredString(properties, "id", $"{path}.id", 128);
        if (id is not null && !_modIds.Add(id))
        {
            AddIssue($"{path}.id", $"Идентификатор модификации \"{id}\" уже используется в документе.");
        }

        var name = ReadRequiredString(properties, "name", $"{path}.name", 256);
        var description = ReadOptionalString(properties, "description", $"{path}.description");
        var category = ReadRequiredMappedValue(
            properties, "category", $"{path}.category", CategoryMap, "категории");
        var sourceUrl = ReadRequiredUrl(properties, "source_url", $"{path}.source_url");
        var downloadUrl = ReadOptionalUrl(properties, "download_url", $"{path}.download_url");
        var version = ReadRequiredString(properties, "version", $"{path}.version", 128);
        var supportedGameVersions = ReadOptionalString(
            properties, "supported_game_versions", $"{path}.supported_game_versions", 512);
        var author = ReadOptionalString(properties, "author", $"{path}.author");
        var updatedAt = ReadOptionalDateTimeOffset(properties, "updated_at", $"{path}.updated_at");
        var trustStatus = ReadRequiredMappedValue(
            properties, "trust_status", $"{path}.trust_status", TrustStatusMap, "статуса проверки");
        var installInstructions = ReadOptionalString(
            properties, "install_instructions", $"{path}.install_instructions");
        var uninstallInstructions = ReadOptionalString(
            properties, "uninstall_instructions", $"{path}.uninstall_instructions");
        var limitations = ReadOptionalString(properties, "limitations", $"{path}.limitations");
        var knownConflicts = ReadOptionalString(properties, "known_conflicts", $"{path}.known_conflicts");
        var expectedSha256 = ReadOptionalSha256(properties, "expected_sha256", $"{path}.expected_sha256");
        var features = ParseModFeatures(properties, $"{path}.features", id);
        var versions = ParseModVersions(properties, $"{path}.versions", id);
        List<ModInstallScenario> installScenarios = _schemaVersion >= 2
            && properties.TryGetValue("install_scenarios", out var scenariosElement)
                ? ParseInstallScenarios(scenariosElement, $"{path}.install_scenarios", id, version, versions)
                : [];
        var compatibilityConfirmed = ReadOptionalBoolean(
            properties, "compatibility_confirmed", $"{path}.compatibility_confirmed");
        var installationVerified = ReadOptionalBoolean(
            properties, "installation_verified", $"{path}.installation_verified");

        if (_validateImportPolicy && trustStatus == CompatibilityTrustStatus.Verified)
        {
            if (compatibilityConfirmed != true)
            {
                AddIssue(
                    $"{path}.compatibility_confirmed",
                    "Для статуса verified требуется явное подтверждение автора: compatibility_confirmed = true.");
            }

            if (installationVerified != true)
            {
                AddIssue(
                    $"{path}.installation_verified",
                    "Для статуса verified требуется явное подтверждение автора: installation_verified = true.");
            }

            if (string.IsNullOrWhiteSpace(supportedGameVersions))
            {
                AddIssue(
                    $"{path}.supported_game_versions",
                    "Для статуса verified должны быть указаны поддерживаемые версии игры.");
            }

            if (string.IsNullOrWhiteSpace(limitations))
            {
                AddIssue(
                    $"{path}.limitations",
                    "Для статуса verified должны быть указаны известные ограничения.");
            }

            if (string.IsNullOrWhiteSpace(uninstallInstructions))
            {
                AddIssue(
                    $"{path}.uninstall_instructions",
                    "Для статуса verified должна быть указана инструкция удаления или отката.");
            }
        }

        if (id is null || name is null || category is null || sourceUrl is null
            || version is null || trustStatus is null)
        {
            return null;
        }

        if (!_validateImportPolicy
            && trustStatus == CompatibilityTrustStatus.Verified
            && !MeetsVerifiedModRequirements(
                supportedGameVersions,
                limitations,
                uninstallInstructions,
                compatibilityConfirmed,
                installationVerified))
        {
            trustStatus = CompatibilityTrustStatus.Unverified;
        }

        return new Mod
        {
            Id = id,
            SteamAppId = appId,
            Name = name,
            Description = description,
            Category = category.Value,
            SourceUrl = sourceUrl,
            DownloadUrl = downloadUrl,
            Version = version,
            SupportedGameVersions = supportedGameVersions,
            Author = author,
            UpdatedAt = updatedAt,
            TrustStatus = trustStatus.Value,
            InstallInstructions = installInstructions,
            UninstallInstructions = uninstallInstructions,
            Limitations = limitations,
            KnownConflicts = knownConflicts,
            ExpectedSha256 = expectedSha256,
            Features = features,
            Versions = versions,
            InstallScenarios = installScenarios
        };
    }

    private List<ModInstallScenario> ParseInstallScenarios(
        JsonElement element,
        string path,
        string? modId,
        string? modVersion,
        IReadOnlyList<ModVersion> versions)
    {
        var scenarios = new List<ModInstallScenario>();
        if (element.ValueKind != JsonValueKind.Array)
        {
            AddIssue(path, "Ожидается массив сценариев установки.");
            return scenarios;
        }

        var knownVersions = new HashSet<string>(StringComparer.Ordinal);
        if (modVersion is not null)
        {
            knownVersions.Add(modVersion);
        }

        foreach (var version in versions)
        {
            knownVersions.Add(version.Version);
        }

        var index = 0;
        foreach (var scenarioElement in element.EnumerateArray())
        {
            var scenarioPath = $"{path}[{index}]";
            if (scenarioElement.ValueKind != JsonValueKind.Object)
            {
                AddIssue(scenarioPath, "Ожидается JSON-объект сценария установки.");
                index++;
                continue;
            }

            var rawJson = scenarioElement.GetRawText();
            var scenarioResult = _scenarioValidator.Parse(rawJson);
            if (!scenarioResult.Succeeded || scenarioResult.Scenario is null)
            {
                foreach (var issue in scenarioResult.Issues)
                {
                    AddIssue(MapScenarioIssuePath(scenarioPath, issue.Path), issue.Message);
                }

                index++;
                continue;
            }

            var scenario = scenarioResult.Scenario;
            var bindingValid = true;
            if (modId is not null && !string.Equals(scenario.ModId, modId, StringComparison.Ordinal))
            {
                AddIssue(
                    $"{scenarioPath}.mod_id",
                    $"Поле mod_id сценария \"{scenario.ModId}\" не совпадает с id модификации \"{modId}\".");
                bindingValid = false;
            }

            if (modVersion is not null && !knownVersions.Contains(scenario.ModVersion))
            {
                AddIssue(
                    $"{scenarioPath}.mod_version",
                    $"Версия \"{scenario.ModVersion}\" не указана у модификации \"{modId}\" (текущая версия или список versions).");
                bindingValid = false;
            }

            if (!_scenarioIds.Add(scenario.ScenarioId))
            {
                AddIssue(
                    $"{scenarioPath}.scenario_id",
                    $"Идентификатор сценария \"{scenario.ScenarioId}\" уже указан в документе.");
                bindingValid = false;
            }

            if (modId is not null && !_scenarioBindings.Add((modId, scenario.ModVersion)))
            {
                AddIssue(
                    $"{scenarioPath}.mod_version",
                    $"Для модификации \"{modId}\" версия \"{scenario.ModVersion}\" уже имеет сценарий.");
                bindingValid = false;
            }

            if (bindingValid && modId is not null)
            {
                scenarios.Add(new ModInstallScenario
                {
                    ModId = modId,
                    ModVersion = scenario.ModVersion,
                    ScenarioId = scenario.ScenarioId,
                    ScenarioJson = rawJson
                });
            }

            index++;
        }

        return scenarios;
    }

    private static string MapScenarioIssuePath(string scenarioBasePath, string scenarioIssuePath)
    {
        if (string.IsNullOrEmpty(scenarioIssuePath) || scenarioIssuePath == "$")
        {
            return scenarioBasePath;
        }

        if (scenarioIssuePath[0] == '$')
        {
            return scenarioBasePath + scenarioIssuePath[1..];
        }

        return $"{scenarioBasePath}.{scenarioIssuePath}";
    }

    private List<ModFeature> ParseModFeatures(
        Dictionary<string, JsonElement> properties,
        string path,
        string? modId)
    {
        if (!properties.TryGetValue("features", out var featuresElement))
        {
            return [];
        }

        var parsed = ParseFeatureObject(featuresElement, path);
        return parsed
            .Select(item => new ModFeature
            {
                ModId = modId ?? string.Empty,
                Feature = item.Feature,
                Value = item.Value
            })
            .ToList();
    }

    private List<ModVersion> ParseModVersions(
        Dictionary<string, JsonElement> properties,
        string path,
        string? modId)
    {
        if (!properties.TryGetValue("versions", out var versionsElement))
        {
            return [];
        }

        if (versionsElement.ValueKind != JsonValueKind.Array)
        {
            AddIssue(path, "Ожидается массив.");
            return [];
        }

        var versions = new List<ModVersion>();
        var seenVersions = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var versionElement in versionsElement.EnumerateArray())
        {
            var versionPath = $"{path}[{index}]";
            if (TryReadProperties(versionElement, versionPath, ModVersionFields, out var versionProperties))
            {
                var version = ReadRequiredString(versionProperties, "version", $"{versionPath}.version", 128);
                if (version is not null && !seenVersions.Add(version))
                {
                    AddIssue($"{versionPath}.version", $"Версия \"{version}\" уже указана у модификации.");
                }

                var downloadUrl = ReadOptionalUrl(versionProperties, "download_url", $"{versionPath}.download_url");
                var supportedGameVersions = ReadOptionalString(
                    versionProperties, "supported_game_versions", $"{versionPath}.supported_game_versions", 512);
                var updatedAt = ReadOptionalDateTimeOffset(
                    versionProperties, "updated_at", $"{versionPath}.updated_at");
                var expectedSha256 = ReadOptionalSha256(
                    versionProperties, "expected_sha256", $"{versionPath}.expected_sha256");

                if (version is not null)
                {
                    versions.Add(new ModVersion
                    {
                        ModId = modId ?? string.Empty,
                        Version = version,
                        DownloadUrl = downloadUrl,
                        SupportedGameVersions = supportedGameVersions,
                        UpdatedAt = updatedAt,
                        ExpectedSha256 = expectedSha256
                    });
                }
            }

            index++;
        }

        return versions;
    }

    private List<(DualSenseFeature Feature, bool? Value)> ParseFeatureObject(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            AddIssue(path, "Ожидается JSON-объект.");
            return [];
        }

        var result = new List<(DualSenseFeature Feature, bool? Value)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            var propertyPath = $"{path}.{property.Name}";
            if (!seen.Add(property.Name))
            {
                AddIssue(propertyPath, "Поле указано повторно.");
                continue;
            }

            if (!FeatureMap.TryGetValue(property.Name, out var feature))
            {
                AddIssue(propertyPath, $"Неизвестная функция DualSense: \"{property.Name}\".");
                continue;
            }

            bool? value;
            if (property.Value.ValueKind == JsonValueKind.True)
            {
                value = true;
            }
            else if (property.Value.ValueKind == JsonValueKind.False)
            {
                value = false;
            }
            else if (property.Value.ValueKind == JsonValueKind.Null)
            {
                value = null;
            }
            else
            {
                AddIssue(propertyPath, "Ожидается true, false или null.");
                continue;
            }

            result.Add((feature, value));
        }

        return result;
    }

    private bool TryReadProperties(
        JsonElement element,
        string path,
        IReadOnlySet<string> allowedFields,
        out Dictionary<string, JsonElement> properties)
    {
        properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (element.ValueKind != JsonValueKind.Object)
        {
            AddIssue(path, "Ожидается JSON-объект.");
            return false;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (properties.ContainsKey(property.Name))
            {
                AddIssue($"{path}.{property.Name}", "Поле указано повторно.");
                continue;
            }

            if (!allowedFields.Contains(property.Name))
            {
                AddIssue($"{path}.{property.Name}", $"Неизвестное поле схемы: \"{property.Name}\".");
                continue;
            }

            properties.Add(property.Name, property.Value);
        }

        return true;
    }

    private int? ReadRequiredInt(
        Dictionary<string, JsonElement> properties,
        string key,
        string path)
    {
        if (!properties.TryGetValue(key, out var element))
        {
            AddIssue(path, "Обязательное поле отсутствует.");
            return null;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
        {
            AddIssue(path, "Ожидается целое число.");
            return null;
        }

        return value;
    }

    private string? ReadRequiredString(
        Dictionary<string, JsonElement> properties,
        string key,
        string path,
        int maxLength)
    {
        if (!properties.TryGetValue(key, out var element))
        {
            AddIssue(path, "Обязательное поле отсутствует.");
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            AddIssue(path, "Ожидается строка.");
            return null;
        }

        var value = element.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            AddIssue(path, "Значение не должно быть пустым.");
            return null;
        }

        if (value.Length > maxLength)
        {
            AddIssue(path, $"Длина значения не должна превышать {maxLength} символов.");
            return null;
        }

        return value;
    }

    private string? ReadOptionalString(
        Dictionary<string, JsonElement> properties,
        string key,
        string path,
        int? maxLength = null)
    {
        if (!properties.TryGetValue(key, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            AddIssue(path, "Ожидается строка или null.");
            return null;
        }

        var value = element.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (maxLength is not null && value.Length > maxLength)
        {
            AddIssue(path, $"Длина значения не должна превышать {maxLength} символов.");
            return null;
        }

        return value;
    }

    private bool? ReadOptionalBoolean(
        Dictionary<string, JsonElement> properties,
        string key,
        string path)
    {
        if (!properties.TryGetValue(key, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.True)
        {
            return true;
        }

        if (element.ValueKind == JsonValueKind.False)
        {
            return false;
        }

        AddIssue(path, "Ожидается true или false.");
        return null;
    }

    private string? ReadRequiredUrl(Dictionary<string, JsonElement> properties, string key, string path)
    {
        if (!properties.TryGetValue(key, out var element))
        {
            AddIssue(path, "Обязательное поле отсутствует.");
            return null;
        }

        if (element.ValueKind == JsonValueKind.Null)
        {
            AddIssue(path, "Обязательное поле отсутствует.");
            return null;
        }

        return ReadUrlElement(element, path);
    }

    private string? ReadOptionalUrl(Dictionary<string, JsonElement> properties, string key, string path)
    {
        if (!properties.TryGetValue(key, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return ReadUrlElement(element, path);
    }

    private string? ReadUrlElement(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            AddIssue(path, "Ожидается строка с абсолютным URL.");
            return null;
        }

        if (!CompatibilityUrl.TryValidateHttpUrl(element.GetString(), out var value, out _))
        {
            AddIssue(path, "Ожидается абсолютный http/https URL длиной не более 2048 символов.");
            return null;
        }

        return value;
    }

    private (DateTimeOffset Value, bool IsDateOnly)? ReadRequiredDateTimeOffset(
        Dictionary<string, JsonElement> properties,
        string key,
        string path)
    {
        if (!properties.TryGetValue(key, out var element))
        {
            AddIssue(path, "Обязательное поле отсутствует.");
            return null;
        }

        return ReadDateTimeOffsetElement(element, path);
    }

    private DateTimeOffset? ReadOptionalDateTimeOffset(
        Dictionary<string, JsonElement> properties,
        string key,
        string path)
    {
        if (!properties.TryGetValue(key, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return ReadDateTimeOffsetElement(element, path)?.Value;
    }

    private (DateTimeOffset Value, bool IsDateOnly)? ReadDateTimeOffsetElement(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            AddIssue(path, "Ожидается дата в формате ISO 8601.");
            return null;
        }

        var value = element.GetString();
        if (string.IsNullOrWhiteSpace(value))
        {
            AddIssue(path, "Ожидается дата в формате ISO 8601.");
            return null;
        }

        var styles = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
        if (DateTimeOffset.TryParseExact(
                value,
                DateOnlyIso8601Format,
                CultureInfo.InvariantCulture,
                styles,
                out var dateOnlyParsed))
        {
            return (dateOnlyParsed, true);
        }

        if (DateTimeOffset.TryParseExact(
                value,
                Iso8601DateTimeFormats,
                CultureInfo.InvariantCulture,
                styles,
                out var parsed))
        {
            return (parsed, false);
        }

        if (!_validateImportPolicy
            && DateTimeOffset.TryParseExact(
                value,
                LegacyStoredDateTimeFormats,
                CultureInfo.InvariantCulture,
                styles,
                out var legacyParsed))
        {
            return (legacyParsed, false);
        }

        AddIssue(path, "Ожидается дата в формате ISO 8601.");
        return null;
    }

    private static bool MeetsVerifiedEntryRequirements(
        CompatibilitySupportStatus supportStatus,
        string? limitations,
        IReadOnlyList<SourceEvidence> sources,
        bool? compatibilityConfirmed)
    {
        return compatibilityConfirmed == true
            && supportStatus != CompatibilitySupportStatus.Unknown
            && !string.IsNullOrWhiteSpace(limitations)
            && sources.Count > 0
            && sources.All(source =>
                !string.IsNullOrWhiteSpace(source.Url) || !string.IsNullOrWhiteSpace(source.Identifier));
    }

    private static bool MeetsVerifiedModRequirements(
        string? supportedGameVersions,
        string? limitations,
        string? uninstallInstructions,
        bool? compatibilityConfirmed,
        bool? installationVerified)
    {
        return compatibilityConfirmed == true
            && installationVerified == true
            && !string.IsNullOrWhiteSpace(supportedGameVersions)
            && !string.IsNullOrWhiteSpace(limitations)
            && !string.IsNullOrWhiteSpace(uninstallInstructions);
    }

    private const string DateOnlyIso8601Format = "yyyy-MM-dd";

    private static readonly string[] Iso8601DateTimeFormats =
    [
        "yyyy-MM-ddTHH:mm:ss.FFFFFFFK",
        "yyyy-MM-ddTHH:mm:ssK"
    ];

    // Legacy stored payloads may contain common ISO-like dates with a space separator or without seconds.
    // A bare time such as "10:00" is deliberately not accepted: DateTimeOffset.TryParse would bind it to
    // today's date and silently make an old catalog look current.
    private static readonly string[] LegacyStoredDateTimeFormats =
    [
        "yyyy-MM-dd HH:mm:ss.FFFFFFFK",
        "yyyy-MM-dd HH:mm:ssK",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd HH:mmK",
        "yyyy-MM-dd HH:mm",
        "yyyy-MM-ddTHH:mm:ss.FFFFFFF",
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-ddTHH:mmK",
        "yyyy-MM-ddTHH:mm"
    ];

    private string? ReadOptionalSha256(
        Dictionary<string, JsonElement> properties,
        string key,
        string path)
    {
        if (!properties.TryGetValue(key, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            AddIssue(path, "Ожидается SHA-256 из 64 шестнадцатеричных символов.");
            return null;
        }

        var value = element.GetString()?.Trim();
        if (value is null || value.Length != 64 || !value.All(Uri.IsHexDigit))
        {
            AddIssue(path, "Ожидается SHA-256 из 64 шестнадцатеричных символов.");
            return null;
        }

        return value.ToLowerInvariant();
    }

    private TEnum? ReadRequiredMappedValue<TEnum>(
        Dictionary<string, JsonElement> properties,
        string key,
        string path,
        IReadOnlyDictionary<string, TEnum> map,
        string description)
        where TEnum : struct, Enum
    {
        var value = ReadRequiredString(properties, key, path, 64);
        if (value is null)
        {
            return null;
        }

        if (map.TryGetValue(value, out var result))
        {
            return result;
        }

        AddIssue(
            path,
            $"Неизвестное значение {description}: \"{value}\". Допустимые значения: {string.Join(", ", map.Keys)}.");
        return null;
    }

    private void AddIssue(string path, string message)
    {
        _issues.Add(new CompatibilityValidationIssue(path, message));
    }
}

using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModInstaller;

/// <summary>
/// Builds a read-only installation plan from the exact download result's verified scenario and
/// trusted status plus a successful staging result. It checks the selected game, mod binding,
/// game version, staged files, and target conflicts in the game directory. It never writes to or
/// deletes from the game or staging directories, never creates backups, and never executes actions.
/// </summary>
public sealed class InstallPlanService : IInstallPlanService
{
    public Task<InstallPlanResult> BuildPlanAsync(
        InstallPlanRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(BuildPlan(request, cancellationToken));
    }

    private static InstallPlanResult BuildPlan(
        InstallPlanRequest request,
        CancellationToken cancellationToken)
    {
        var download = request.DownloadResult;
        if (download is null || !download.Succeeded || download.Scenario is null)
        {
            return Failure(
                InstallPlanStatus.InvalidDownload,
                "Нет успешного результата загрузки с проверенным сценарием; план установки не построен.");
        }

        if (download.TrustStatus is null || !Enum.IsDefined(download.TrustStatus.Value))
        {
            return Failure(
                InstallPlanStatus.InvalidDownload,
                "В результате загрузки отсутствует корректный статус проверки; план установки не построен.");
        }

        if (!TryNormalizeSha256(download.ComputedSha256, out var archiveSha256))
        {
            return Failure(
                InstallPlanStatus.InvalidDownload,
                "В результате загрузки отсутствует корректный SHA-256 архива; план установки не построен.");
        }

        if (!string.IsNullOrWhiteSpace(download.ExpectedSha256))
        {
            if (!TryNormalizeSha256(download.ExpectedSha256, out var expectedSha256)
                || !string.Equals(expectedSha256, archiveSha256, StringComparison.Ordinal))
            {
                return Failure(
                    InstallPlanStatus.InvalidDownload,
                    "Ожидаемый и вычисленный SHA-256 архива в результате загрузки не совпадают; план установки не построен.");
            }
        }

        var scenarioValidation = InstallScenarioParser.ValidateModel(download.Scenario);
        if (!scenarioValidation.Succeeded)
        {
            return Failure(
                InstallPlanStatus.InvalidScenario,
                "Проверенный сценарий установки недействителен; план установки не построен.",
                scenarioValidation.Issues
                    .Select(issue => new CompatibilityValidationIssue(issue.Path, issue.Message))
                    .ToList());
        }

        var scenario = download.Scenario;
        var trustStatus = download.TrustStatus.Value;
        cancellationToken.ThrowIfCancellationRequested();

        var gameResult = ValidateGame(request.Game, out var gameRoot);
        if (gameResult is not null)
        {
            return gameResult;
        }

        var game = request.Game!;
        var modResult = ValidateMod(request.Mod, game, scenario, trustStatus, out var mod, out var exactVersion);
        if (modResult is not null)
        {
            return modResult;
        }

        var stagingValidation = ValidateStaging(
            request.StagingResult,
            scenario,
            archiveSha256,
            cancellationToken,
            out var stagingRoot,
            out var stagedByActionId);
        if (stagingValidation is not null)
        {
            return stagingValidation;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var targetResult = BuildActions(
            gameRoot,
            scenario,
            stagingRoot!,
            stagedByActionId!,
            cancellationToken,
            out var actions,
            out var existingTargetCount);
        if (targetResult is not null)
        {
            return targetResult;
        }

        var warnings = BuildWarnings(
            game,
            mod!,
            trustStatus,
            download.IsSha256Verified,
            scenario,
            exactVersion,
            existingTargetCount);
        var plan = new InstallPlan(
            game.Name,
            game.SteamAppId,
            gameRoot,
            NormalizeOptional(game.InstalledVersion),
            mod!.Id,
            scenario.ModVersion,
            mod.Name,
            scenario.ScenarioId,
            archiveSha256,
            trustStatus,
            stagingRoot!,
            actions.AsReadOnly(),
            warnings.AsReadOnly());
        var unverifiedText = plan.RequiresUnverifiedConfirmation
            ? " Требуется дополнительное подтверждение предупреждения Unverified и обычное подтверждение перед любым будущим изменением файлов."
            : " Требуется обычное подтверждение перед любым будущим изменением файлов.";
        var message =
            $"План установки готов: действий — {actions.Count}, предупреждений — {warnings.Count}.{unverifiedText} Игровые файлы не изменялись.";
        return new InstallPlanResult(InstallPlanStatus.Ready, plan, message, []);
    }

    private static InstallPlanResult? ValidateGame(Game? game, out string gameRoot)
    {
        gameRoot = string.Empty;
        if (game is null)
        {
            return Failure(InstallPlanStatus.InvalidGame, "Игра не выбрана; план установки не построен.");
        }

        if (!game.IsInstalled)
        {
            return Failure(
                InstallPlanStatus.InvalidGame,
                "Выбранная игра не установлена; план установки не построен.");
        }

        if (game.SteamAppId <= 0)
        {
            return Failure(
                InstallPlanStatus.InvalidGame,
                "У выбранной игры отсутствует корректный Steam AppID; план установки не построен.");
        }

        if (string.IsNullOrWhiteSpace(game.Name) || string.IsNullOrWhiteSpace(game.InstallPath))
        {
            return Failure(
                InstallPlanStatus.InvalidGame,
                "У выбранной игры отсутствует название или путь установки; план установки не построен.");
        }

        try
        {
            if (!Path.IsPathFullyQualified(game.InstallPath))
            {
                return Failure(
                    InstallPlanStatus.InvalidGame,
                    "Путь установки выбранной игры должен быть абсолютным; план установки не построен.");
            }

            gameRoot = Path.GetFullPath(game.InstallPath);
            if (!Directory.Exists(gameRoot))
            {
                return Failure(
                    InstallPlanStatus.InvalidGame,
                    $"Папка выбранной игры не найдена: {gameRoot}. План установки не построен.");
            }

            var attributes = File.GetAttributes(gameRoot);
            if ((attributes & FileAttributes.Directory) == 0)
            {
                return Failure(
                    InstallPlanStatus.InvalidGame,
                    $"Путь установки выбранной игры не является папкой: {gameRoot}.");
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return Failure(
                    InstallPlanStatus.InvalidGame,
                    $"Папка выбранной игры является ссылкой или точкой повторной обработки (junction); план установки не построен: {gameRoot}.");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Failure(
                InstallPlanStatus.StorageError,
                "Не удалось проверить папку выбранной игры; план установки не построен.");
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Failure(
                InstallPlanStatus.InvalidGame,
                "Путь установки выбранной игры некорректен; план установки не построен.");
        }

        return null;
    }

    private static InstallPlanResult? ValidateMod(
        Mod? mod,
        Game game,
        InstallScenario scenario,
        CompatibilityTrustStatus downloadTrustStatus,
        out Mod? validatedMod,
        out ModVersion? exactVersion)
    {
        validatedMod = null;
        exactVersion = null;
        if (mod is null)
        {
            return Failure(InstallPlanStatus.InvalidMod, "Модификация не выбрана; план установки не построен.");
        }

        if (string.IsNullOrWhiteSpace(mod.Id)
            || string.IsNullOrWhiteSpace(mod.Name)
            || string.IsNullOrWhiteSpace(mod.Version)
            || mod.SteamAppId <= 0
            || !Enum.IsDefined(mod.TrustStatus))
        {
            return Failure(
                InstallPlanStatus.InvalidMod,
                "Метаданные модификации неполны или некорректны; план установки не построен.");
        }

        if (mod.SteamAppId != game.SteamAppId)
        {
            return Failure(
                InstallPlanStatus.ModGameMismatch,
                $"Модификация относится к другой игре (Steam AppID {mod.SteamAppId}), а выбрана игра «{game.Name}» (AppID {game.SteamAppId}).");
        }

        if (!string.Equals(scenario.ModId, mod.Id, StringComparison.Ordinal))
        {
            return Failure(
                InstallPlanStatus.ModVersionMismatch,
                $"Сценарий привязан к другой модификации: ожидается «{mod.Id}», указано «{scenario.ModId}».");
        }

        exactVersion = mod.Versions?.FirstOrDefault(
            version => version is not null
                && string.Equals(version.ModId, mod.Id, StringComparison.Ordinal)
                && string.Equals(version.Version, scenario.ModVersion, StringComparison.Ordinal));
        if (!string.Equals(scenario.ModVersion, mod.Version, StringComparison.Ordinal)
            && exactVersion is null)
        {
            return Failure(
                InstallPlanStatus.ModVersionMismatch,
                $"Версия «{scenario.ModVersion}» модификации «{mod.Id}» отсутствует в метаданных выбранной модификации.");
        }

        if (mod.TrustStatus != downloadTrustStatus)
        {
            return Failure(
                InstallPlanStatus.InvalidMod,
                "Статус проверки модификации не совпадает со статусом из проверенного результата загрузки; обновите данные и повторите.");
        }

        validatedMod = mod;
        return null;
    }

    private static InstallPlanResult? ValidateStaging(
        ModArchiveStagingResult? stagingResult,
        InstallScenario scenario,
        string expectedArchiveSha256,
        CancellationToken cancellationToken,
        out string? stagingRoot,
        out Dictionary<string, StagedArchiveFile>? stagedByActionId)
    {
        stagingRoot = null;
        stagedByActionId = null;
        if (stagingResult is null || !stagingResult.Succeeded || string.IsNullOrWhiteSpace(stagingResult.StagingDirectoryPath))
        {
            return Failure(
                InstallPlanStatus.InvalidStaging,
                "Нет успешного результата staging с временной папкой; план установки не построен.");
        }

        if (stagingResult.Files is null)
        {
            return Failure(
                InstallPlanStatus.InvalidStaging,
                "В результате staging отсутствует список извлечённых файлов; план установки не построен.");
        }

        if (!TryNormalizeSha256(stagingResult.ArchiveSha256, out var stagedArchiveSha256))
        {
            return Failure(
                InstallPlanStatus.InvalidStaging,
                "В результате staging отсутствует корректный SHA-256 архива; план установки не построен.",
                [new CompatibilityValidationIssue(
                    "$.staging.archiveSha256",
                    "Результат staging не содержит корректного SHA-256 архива.")]);
        }

        if (!string.Equals(stagedArchiveSha256, expectedArchiveSha256, StringComparison.Ordinal))
        {
            return Failure(
                InstallPlanStatus.InvalidStaging,
                "Результат staging относится к другому архиву и не совпадает с загруженной версией модификации; план установки не построен.",
                [new CompatibilityValidationIssue(
                    "$.staging.archiveSha256",
                    "SHA-256 архива в результате staging не совпадает с SHA-256 загруженного архива.")]);
        }

        if (string.IsNullOrWhiteSpace(stagingResult.ScenarioId)
            || !string.Equals(stagingResult.ScenarioId, scenario.ScenarioId, StringComparison.Ordinal))
        {
            return Failure(
                InstallPlanStatus.InvalidStaging,
                "Результат staging относится к другому сценарию установки; план установки не построен.",
                [new CompatibilityValidationIssue(
                    "$.staging.scenarioId",
                    "Идентификатор сценария в результате staging не совпадает с проверенным сценарием загрузки.")]);
        }

        try
        {
            if (!Path.IsPathFullyQualified(stagingResult.StagingDirectoryPath))
            {
                return Failure(
                    InstallPlanStatus.InvalidStaging,
                    "Путь staging-папки должен быть абсолютным; план установки не построен.");
            }

            var root = Path.GetFullPath(stagingResult.StagingDirectoryPath);
            if (!Directory.Exists(root))
            {
                return Failure(
                    InstallPlanStatus.InvalidStaging,
                    $"Временная staging-папка не найдена: {root}.");
            }

            var rootAttributes = File.GetAttributes(root);
            if ((rootAttributes & FileAttributes.Directory) == 0
                || (rootAttributes & FileAttributes.ReparsePoint) != 0)
            {
                return Failure(
                    InstallPlanStatus.InvalidStaging,
                    "Временная staging-папка не является обычной папкой; план установки не построен.");
            }

            var map = new Dictionary<string, StagedArchiveFile>(StringComparer.OrdinalIgnoreCase);
            foreach (var staged in stagingResult.Files)
            {
                if (staged is null
                    || string.IsNullOrWhiteSpace(staged.ActionId)
                    || string.IsNullOrWhiteSpace(staged.SourcePath)
                    || string.IsNullOrWhiteSpace(staged.TargetPath)
                    || string.IsNullOrWhiteSpace(staged.StagedRelativePath)
                    || staged.SizeBytes < 0
                    || !IsValidSha256(staged.Sha256))
                {
                    return Failure(
                        InstallPlanStatus.InvalidStaging,
                        "Результат staging содержит неполное или некорректное сопоставление действия, размера и SHA-256 файла; план установки не построен.");
                }

                if (!map.TryAdd(staged.ActionId, staged))
                {
                    return Failure(
                        InstallPlanStatus.InvalidStaging,
                        $"Результат staging содержит повторяющееся действие \"{staged.ActionId}\"; план установки не построен.");
                }
            }

            var expectedActionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var metadataByStagedPath = new Dictionary<string, (long SizeBytes, string Sha256)>(
                OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal);
            for (var index = 0; index < scenario.Actions.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var action = scenario.Actions[index];
                if (action.Operation != InstallScenarioOperation.CopyFile)
                {
                    continue;
                }

                expectedActionIds.Add(action.ActionId);
                if (!map.TryGetValue(action.ActionId, out var staged))
                {
                    return Failure(
                        InstallPlanStatus.InvalidStaging,
                        $"В результате staging отсутствует файл для действия copy_file \"{action.ActionId}\".",
                        [new CompatibilityValidationIssue(
                            $"$.actions[{index}].source",
                            "Для действия copy_file нет сопоставления со staged-файлом.")]);
                }

                if (!string.Equals(staged.SourcePath, action.SourcePath, StringComparison.Ordinal)
                    || !string.Equals(staged.TargetPath, action.TargetPath, StringComparison.Ordinal))
                {
                    return Failure(
                        InstallPlanStatus.InvalidStaging,
                        $"Сопоставление staging для действия \"{action.ActionId}\" не совпадает со сценарием.",
                        [new CompatibilityValidationIssue(
                            $"$.actions[{index}]",
                            "SourcePath или TargetPath в результате staging не совпадает с проверенным сценарием.")]);
                }

                if (!TryResolveContainedFile(
                        root,
                        staged.StagedRelativePath,
                        out var stagedFullPath,
                        out var stagedFile,
                        out var stagingIssue))
                {
                    return stagingIssue!.Value.IsStorageError
                        ? Failure(
                            InstallPlanStatus.StorageError,
                            "Не удалось проверить staged-файл; план установки не построен.")
                        : Failure(
                            InstallPlanStatus.InvalidStaging,
                            $"Staged-файл для действия \"{action.ActionId}\" отсутствует или небезопасен: {stagingIssue.Value.Message}",
                            [new CompatibilityValidationIssue(
                                $"$.actions[{index}].source",
                                stagingIssue.Value.Message)]);
                }

                if (stagedFile!.Length != staged.SizeBytes)
                {
                    return Failure(
                        InstallPlanStatus.InvalidStaging,
                        $"Фактический размер staged-файла для действия \"{action.ActionId}\" не совпадает с размером, зафиксированным при извлечении.",
                        [new CompatibilityValidationIssue(
                            $"$.actions[{index}].source",
                            "Размер staged-файла на диске не совпадает с зафиксированным SizeBytes.")]);
                }

                var stagedSha256 = staged.Sha256!.Trim().ToLowerInvariant();
                if (metadataByStagedPath.TryGetValue(stagedFullPath, out var existingMetadata))
                {
                    if (existingMetadata.SizeBytes != staged.SizeBytes
                        || !string.Equals(existingMetadata.Sha256, stagedSha256, StringComparison.Ordinal))
                    {
                        return Failure(
                            InstallPlanStatus.InvalidStaging,
                            $"Для одного staged-файла указаны разные размер или SHA-256 (действие \"{action.ActionId}\"); план установки не построен.",
                            [new CompatibilityValidationIssue(
                                $"$.actions[{index}].source",
                                "Повторно используемый staged-файл имеет противоречивые метаданные размера или SHA-256.")]);
                    }
                }
                else
                {
                    metadataByStagedPath.Add(stagedFullPath, (staged.SizeBytes, stagedSha256));
                }
            }

            foreach (var actionId in map.Keys)
            {
                if (!expectedActionIds.Contains(actionId))
                {
                    return Failure(
                        InstallPlanStatus.InvalidStaging,
                        $"Результат staging содержит лишнее действие \"{actionId}\", отсутствующее в сценарии.",
                        [new CompatibilityValidationIssue(
                            "$.staging.files",
                            $"Лишнее сопоставление staging для действия \"{actionId}\".")]);
                }
            }

            stagingRoot = root;
            stagedByActionId = map;
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Failure(
                InstallPlanStatus.StorageError,
                "Не удалось проверить временную staging-папку; план установки не построен.");
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Failure(
                InstallPlanStatus.InvalidStaging,
                "Путь временной staging-папки некорректен; план установки не построен.");
        }
    }

    private static InstallPlanResult? BuildActions(
        string gameRoot,
        InstallScenario scenario,
        string stagingRoot,
        Dictionary<string, StagedArchiveFile> stagedByActionId,
        CancellationToken cancellationToken,
        out List<InstallPlanAction> actions,
        out int existingTargetCount)
    {
        actions = [];
        existingTargetCount = 0;
        var issues = new List<CompatibilityValidationIssue>();
        var storageFailed = false;
        var directoryCache = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < scenario.Actions.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var action = scenario.Actions[index];
            if (!InstallScenarioPathRules.TryValidateRelativePath(
                    action.TargetPath,
                    out var normalizedTarget,
                    out var targetError))
            {
                issues.Add(new CompatibilityValidationIssue(
                    $"$.actions[{index}].target",
                    $"Целевой путь не прошёл повторную проверку: {targetError}"));
                continue;
            }

            var targetSegments = normalizedTarget.Split('/');
            var leafName = targetSegments[^1];
            try
            {
                var parentPath = gameRoot;
                var parentMissing = false;
                var pathConflict = false;
                for (var segmentIndex = 0; segmentIndex < targetSegments.Length - 1; segmentIndex++)
                {
                    var segment = targetSegments[segmentIndex];
                    if (parentMissing)
                    {
                        break;
                    }

                    var existingParent = FindExistingEntry(parentPath, segment, directoryCache);
                    if (existingParent is null)
                    {
                        if (ExistsThroughAlternativeWindowsName(parentPath, segment))
                        {
                            issues.Add(new CompatibilityValidationIssue(
                                $"$.actions[{index}].target",
                                $"Компонент пути \"{segment}\" разрешается через короткое или альтернативное имя Windows в существующий путь; изменение файлов через него небезопасно."));
                            pathConflict = true;
                            break;
                        }

                        parentMissing = true;
                        continue;
                    }

                    var parentAttributes = File.GetAttributes(existingParent);
                    if ((parentAttributes & FileAttributes.ReparsePoint) != 0)
                    {
                        issues.Add(new CompatibilityValidationIssue(
                            $"$.actions[{index}].target",
                            $"Компонент пути \"{segment}\" является ссылкой или точкой повторной обработки (junction); изменение файлов через него небезопасно."));
                        pathConflict = true;
                        break;
                    }

                    if ((parentAttributes & FileAttributes.Directory) == 0)
                    {
                        issues.Add(new CompatibilityValidationIssue(
                            $"$.actions[{index}].target",
                            $"Родительский путь \"{segment}\" занят файлом и не может содержать \"{normalizedTarget}\"."));
                        pathConflict = true;
                        break;
                    }

                    parentPath = existingParent;
                }

                if (pathConflict)
                {
                    continue;
                }

                var existingTarget = parentMissing
                    ? null
                    : FindExistingEntry(parentPath, leafName, directoryCache);
                if (existingTarget is null
                    && !parentMissing
                    && ExistsThroughAlternativeWindowsName(parentPath, leafName))
                {
                    issues.Add(new CompatibilityValidationIssue(
                        $"$.actions[{index}].target",
                        $"Цель \"{normalizedTarget}\" разрешается через короткое или альтернативное имя Windows в существующий файл или папку; план не может считать цель отсутствующей, поэтому изменение небезопасно."));
                    continue;
                }

                InstallPlanTargetState targetState;
                var resolvedTargetPath = existingTarget
                    ?? (parentMissing
                        ? Path.GetFullPath(Path.Combine(
                            gameRoot,
                            normalizedTarget.Replace('/', Path.DirectorySeparatorChar)))
                        : Path.GetFullPath(Path.Combine(parentPath, leafName)));

                if (!IsStrictlyBelowRoot(gameRoot, resolvedTargetPath))
                {
                    issues.Add(new CompatibilityValidationIssue(
                        $"$.actions[{index}].target",
                        "Целевой путь выходит за пределы папки игры."));
                    continue;
                }

                if (existingTarget is not null)
                {
                    var targetAttributes = File.GetAttributes(existingTarget);
                    if ((targetAttributes & FileAttributes.ReparsePoint) != 0)
                    {
                        issues.Add(new CompatibilityValidationIssue(
                            $"$.actions[{index}].target",
                            $"Цель \"{normalizedTarget}\" является ссылкой или точкой повторной обработки (junction); изменение файла небезопасно."));
                        continue;
                    }

                    if ((targetAttributes & FileAttributes.Directory) != 0)
                    {
                        issues.Add(new CompatibilityValidationIssue(
                            $"$.actions[{index}].target",
                            action.Operation == InstallScenarioOperation.CopyFile
                                ? $"Цель \"{normalizedTarget}\" является папкой; copy_file не может заменить папку файлом."
                                : $"Цель \"{normalizedTarget}\" является папкой; delete_file удаляет только обычный файл."));
                        continue;
                    }

                    targetState = InstallPlanTargetState.ExistingFile;
                }
                else
                {
                    if (action.Operation == InstallScenarioOperation.DeleteFile)
                    {
                        issues.Add(new CompatibilityValidationIssue(
                            $"$.actions[{index}].target",
                            $"Цель \"{normalizedTarget}\" для delete_file не найдена; удалять нечего и резервная копия невозможна."));
                        continue;
                    }

                    targetState = InstallPlanTargetState.Missing;
                }

                if (action.Operation == InstallScenarioOperation.CopyFile)
                {
                    if (!TryResolveContainedFile(
                            stagingRoot,
                            stagedByActionId[action.ActionId].StagedRelativePath,
                            out _,
                            out _,
                            out var stagingIssue))
                    {
                        if (stagingIssue!.Value.IsStorageError)
                        {
                            storageFailed = true;
                            issues.Add(new CompatibilityValidationIssue(
                                $"$.actions[{index}].source",
                                "Не удалось проверить staged-файл перед построением плана."));
                        }
                        else
                        {
                            issues.Add(new CompatibilityValidationIssue(
                                $"$.actions[{index}].source",
                                stagingIssue.Value.Message));
                        }

                        continue;
                    }

                    if (targetState == InstallPlanTargetState.ExistingFile)
                    {
                        existingTargetCount++;
                    }

                    var backupRequired = targetState == InstallPlanTargetState.ExistingFile;
                    var description = backupRequired
                        ? $"Скопировать «{action.SourcePath}» в «{normalizedTarget}»: файл уже существует, перед заменой потребуется резервная копия (backup_policy = {FormatPolicy(action.BackupPolicy)})."
                        : $"Скопировать «{action.SourcePath}» в «{normalizedTarget}»: целевой файл отсутствует, при применении он будет создан (backup_policy = {FormatPolicy(action.BackupPolicy)}, резервная копия не требуется).";
                    var staged = stagedByActionId[action.ActionId];
                    actions.Add(new InstallPlanAction(
                        action.ActionId,
                        action.Operation,
                        action.SourcePath,
                        normalizedTarget,
                        resolvedTargetPath,
                        action.BackupPolicy,
                        targetState,
                        backupRequired,
                        staged.StagedRelativePath,
                        staged.SizeBytes,
                        staged.Sha256!.Trim().ToLowerInvariant(),
                        description));
                }
                else
                {
                    existingTargetCount++;
                    var description =
                        $"Удалить «{normalizedTarget}»: файл существует, перед удалением потребуется резервная копия (backup_policy = {FormatPolicy(action.BackupPolicy)}).";
                    actions.Add(new InstallPlanAction(
                        action.ActionId,
                        action.Operation,
                        null,
                        normalizedTarget,
                        resolvedTargetPath,
                        action.BackupPolicy,
                        targetState,
                        BackupRequired: true,
                        StagedRelativePath: null,
                        StagedFileSizeBytes: null,
                        StagedFileSha256: null,
                        description));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                storageFailed = true;
                issues.Add(new CompatibilityValidationIssue(
                    $"$.actions[{index}].target",
                    "Не удалось прочитать состояние целевого пути в папке игры."));
            }
        }

        if (issues.Count > 0)
        {
            return Failure(
                storageFailed ? InstallPlanStatus.StorageError : InstallPlanStatus.TargetConflict,
                storageFailed
                    ? "Не удалось проверить целевые пути в папке игры; план установки не построен."
                    : "Обнаружены конфликты целевых файлов; план установки не может быть подтверждён.",
                issues);
        }

        return null;
    }

    private static List<InstallPlanWarning> BuildWarnings(
        Game game,
        Mod mod,
        CompatibilityTrustStatus trustStatus,
        bool isSha256Verified,
        InstallScenario scenario,
        ModVersion? exactVersion,
        int existingTargetCount)
    {
        var warnings = new List<InstallPlanWarning>();
        if (trustStatus == CompatibilityTrustStatus.Unverified)
        {
            warnings.Add(new InstallPlanWarning(
                InstallPlanWarningCode.UnverifiedTrustStatus,
                "Статус модификации Unverified: совместимость не подтверждена. Для установки потребуется дополнительное подтверждение предупреждения."));
        }

        if (!isSha256Verified)
        {
            warnings.Add(new InstallPlanWarning(
                InstallPlanWarningCode.ArchiveHashNotVerified,
                "SHA-256 архива не был подтверждён известным хешем каталога; совпадение вычисленного хеша не является гарантией безопасности."));
        }

        var installedVersion = NormalizeOptional(game.InstalledVersion);
        var supportedVersions = GetSupportedGameVersions(mod, scenario, exactVersion);
        if (installedVersion is null)
        {
            warnings.Add(new InstallPlanWarning(
                InstallPlanWarningCode.GameVersionUnknown,
                "Версия установленной игры не указана; совместимость с версией игры проверить не удалось."));
        }

        if (supportedVersions is null)
        {
            warnings.Add(new InstallPlanWarning(
                InstallPlanWarningCode.SupportedGameVersionsMissing,
                $"Для модификации не указаны поддерживаемые версии игры; совместимость с версией «{installedVersion ?? "не указана"}» проверить не удалось."));
        }
        else if (installedVersion is not null)
        {
            switch (InstallGameVersionMatcher.Evaluate(installedVersion, supportedVersions))
            {
                case GameVersionCompatibility.Matched:
                    break;
                case GameVersionCompatibility.Mismatch:
                    warnings.Add(new InstallPlanWarning(
                        InstallPlanWarningCode.GameVersionMismatch,
                        $"Установленная версия игры «{installedVersion}» не входит в поддерживаемые версии «{supportedVersions}»; установка может быть несовместима."));
                    break;
                case GameVersionCompatibility.NotCheckable:
                    var message = GameVersionFormat.IsExplicitBuildId(installedVersion)
                        ? $"Установленная версия игры задана как сборка «{installedVersion}»; обычную версию игры определить нельзя, поэтому совместимость с поддерживаемыми версиями «{supportedVersions}» проверить не удалось."
                        : $"Установленную версию игры «{installedVersion}» нельзя сравнить с поддерживаемыми версиями «{supportedVersions}», так как они заданы только сборками; совместимость проверить не удалось.";
                    warnings.Add(new InstallPlanWarning(
                        InstallPlanWarningCode.GameVersionNotCheckable,
                        message));
                    break;
            }
        }

        var knownConflicts = NormalizeOptional(mod.KnownConflicts);
        if (knownConflicts is not null)
        {
            warnings.Add(new InstallPlanWarning(
                InstallPlanWarningCode.KnownConflicts,
                $"Известные конфликты модификации: {knownConflicts}"));
        }

        if (existingTargetCount > 0)
        {
            warnings.Add(new InstallPlanWarning(
                InstallPlanWarningCode.ExistingFilesWillBeModified,
                $"Будут изменены существующие файлы: {existingTargetCount}. Перед будущим применением для них потребуется резервная копия."));
        }

        return warnings;
    }

    private static string? GetSupportedGameVersions(
        Mod mod,
        InstallScenario scenario,
        ModVersion? exactVersion)
    {
        var isCurrentVersion = string.Equals(scenario.ModVersion, mod.Version, StringComparison.Ordinal);
        if (isCurrentVersion)
        {
            return NormalizeOptional(mod.SupportedGameVersions)
                ?? NormalizeOptional(exactVersion?.SupportedGameVersions);
        }

        return NormalizeOptional(exactVersion?.SupportedGameVersions);
    }

    private static bool TryResolveContainedFile(
        string root,
        string relativePath,
        out string fullPath,
        out FileInfo? file,
        out (bool IsStorageError, string Message)? issue)
    {
        fullPath = string.Empty;
        file = null;
        issue = null;
        if (!InstallScenarioPathRules.TryValidateRelativePath(relativePath, out var normalized, out var error))
        {
            issue = (false, $"Путь staged-файла недопустим: {error}");
            return false;
        }

        var candidate = Path.GetFullPath(Path.Combine(
            root,
            normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsStrictlyBelowRoot(root, candidate))
        {
            issue = (false, "Путь staged-файла выходит за пределы staging-папки.");
            return false;
        }

        var segments = normalized.Split('/');
        var current = root;
        try
        {
            for (var index = 0; index < segments.Length; index++)
            {
                var segment = segments[index];
                string? entry = null;
                if (!Directory.Exists(current))
                {
                    issue = (false, "Компонент пути staged-файла отсутствует.");
                    return false;
                }

                foreach (var candidateEntry in Directory.EnumerateFileSystemEntries(current))
                {
                    if (string.Equals(Path.GetFileName(candidateEntry), segment, StringComparison.OrdinalIgnoreCase))
                    {
                        entry = candidateEntry;
                        break;
                    }
                }

                if (entry is null)
                {
                    if (ExistsThroughAlternativeWindowsName(current, segment))
                    {
                        issue = (false,
                            $"Компонент пути staged-файла \"{segment}\" разрешается через короткое или альтернативное имя Windows в существующий путь.");
                        return false;
                    }

                    issue = (false, $"Staged-файл или его папка отсутствует: \"{normalized}\".");
                    return false;
                }

                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    issue = (false,
                        "Компонент пути staged-файла является ссылкой или точкой повторной обработки (junction).");
                    return false;
                }

                if (index < segments.Length - 1)
                {
                    if ((attributes & FileAttributes.Directory) == 0)
                    {
                        issue = (false, $"Родительский путь staged-файла занят файлом: \"{segment}\".");
                        return false;
                    }

                    current = entry;
                }
                else
                {
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        issue = (false, $"Staged-файл \"{normalized}\" оказался папкой.");
                        return false;
                    }

                    fullPath = entry;
                    file = new FileInfo(entry);
                    return true;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            issue = (true, "Не удалось прочитать staged-файл.");
            return false;
        }

        issue = (false, $"Staged-файл не найден: \"{normalized}\".");
        return false;
    }

    private static bool ExistsThroughAlternativeWindowsName(string directory, string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var candidate = Path.Combine(directory, name);
        return File.Exists(candidate) || Directory.Exists(candidate);
    }

    private static bool IsValidSha256(string? value)
    {
        return TryNormalizeSha256(value, out _);
    }

    private static bool TryNormalizeSha256(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Length != 64 || !trimmed.All(Uri.IsHexDigit))
        {
            return false;
        }

        normalized = trimmed.ToLowerInvariant();
        return true;
    }

    private static string? FindExistingEntry(
        string directory,
        string name,
        Dictionary<string, IReadOnlyList<string>> cache)
    {
        if (!cache.TryGetValue(directory, out var entries))
        {
            entries = Directory.Exists(directory)
                ? Directory.EnumerateFileSystemEntries(directory).ToArray()
                : [];
            cache[directory] = entries;
        }

        return entries.FirstOrDefault(
            entry => string.Equals(Path.GetFileName(entry), name, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsStrictlyBelowRoot(string rootFull, string pathFull)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(pathFull, rootFull, comparison))
        {
            return false;
        }

        var rootWithSeparator = Path.EndsInDirectorySeparator(rootFull)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;
        return pathFull.StartsWith(rootWithSeparator, comparison);
    }

    private static string FormatPolicy(InstallScenarioBackupPolicy policy)
    {
        return policy == InstallScenarioBackupPolicy.Required
            ? InstallScenarioContract.BackupRequiredPolicy
            : InstallScenarioContract.BackupIfExistsPolicy;
    }

    private static string? NormalizeOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static InstallPlanResult Failure(
        InstallPlanStatus status,
        string message,
        IReadOnlyList<CompatibilityValidationIssue>? issues = null)
    {
        return new InstallPlanResult(status, null, message, issues ?? []);
    }
}

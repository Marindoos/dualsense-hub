using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace DualSenseHub.Database;

/// <summary>
/// Reads controlled install scenarios from the local application catalog only.
/// Every read is bound to the exact mod id and mod version and revalidates both the stored scenario JSON
/// and its binding before returning it. The install target snapshot also returns the exact version's
/// trust status, download URL, and expected SHA-256 from the same deferred read transaction.
/// </summary>
public sealed class InstallScenarioCatalog(
    DbContextOptions<HubDbContext> options,
    IInstallScenarioValidator scenarioValidator) : IInstallScenarioCatalog
{
    private readonly IInstallScenarioValidator _scenarioValidator =
        scenarioValidator ?? throw new ArgumentNullException(nameof(scenarioValidator));

    public async Task<InstallScenarioLookupResult> GetInstallScenarioAsync(
        string modId,
        string modVersion,
        CancellationToken cancellationToken = default)
    {
        var target = await GetInstallTargetAsync(modId, modVersion, cancellationToken);
        return target.Status switch
        {
            InstallScenarioLookupStatus.Found when target.Scenario is not null =>
                new InstallScenarioLookupResult(
                    InstallScenarioLookupStatus.Found,
                    target.Scenario,
                    []),
            InstallScenarioLookupStatus.NotFound =>
                new InstallScenarioLookupResult(
                    InstallScenarioLookupStatus.NotFound,
                    null,
                    []),
            _ => new InstallScenarioLookupResult(
                InstallScenarioLookupStatus.Invalid,
                null,
                target.Issues)
        };
    }

    public async Task<InstallTargetLookupResult> GetInstallTargetAsync(
        string modId,
        string modVersion,
        CancellationToken cancellationToken = default)
    {
        if (!TryNormalizeRequestedValue(
                modId,
                InstallScenarioContract.MaxModIdLength,
                out var normalizedModId))
        {
            return Invalid(
                "$.mod_id",
                "Идентификатор модификации должен быть непустой строкой без управляющих символов длиной не более 128 символов.");
        }

        if (!TryNormalizeRequestedValue(
                modVersion,
                InstallScenarioContract.MaxModVersionLength,
                out var normalizedModVersion))
        {
            return Invalid(
                "$.mod_version",
                "Версия модификации должна быть непустой строкой без управляющих символов длиной не более 128 символов.");
        }

        await using var db = new HubDbContext(options);
        await using var transaction = await CompatibilityRepository.BeginDeferredReadTransactionAsync(
            db,
            cancellationToken);

        var stored = await db.ModInstallScenarios
            .AsNoTracking()
            .SingleOrDefaultAsync(
                scenario => scenario.ModId == normalizedModId
                    && scenario.ModVersion == normalizedModVersion,
                cancellationToken);
        if (stored is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return new InstallTargetLookupResult(
                InstallScenarioLookupStatus.NotFound,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                []);
        }

        var issues = new List<CompatibilityValidationIssue>();
        if (!string.Equals(stored.ModId, normalizedModId, StringComparison.Ordinal))
        {
            issues.Add(new CompatibilityValidationIssue(
                "$.mod_id",
                "Сохранённая запись сценария не совпадает с запрошенным mod_id."));
        }

        if (!string.Equals(stored.ModVersion, normalizedModVersion, StringComparison.Ordinal))
        {
            issues.Add(new CompatibilityValidationIssue(
                "$.mod_version",
                "Сохранённая запись сценария не совпадает с запрошенной версией модификации."));
        }

        var mod = await db.Mods
            .AsNoTracking()
            .Include(item => item.Versions)
            .SingleOrDefaultAsync(item => item.Id == normalizedModId, cancellationToken);
        ModVersion? exactVersion = null;
        if (mod is null)
        {
            issues.Add(new CompatibilityValidationIssue(
                "$.mod_id",
                $"Модификация \"{normalizedModId}\" отсутствует в текущем каталоге."));
        }
        else
        {
            exactVersion = mod.Versions.FirstOrDefault(version =>
                string.Equals(version.Version, normalizedModVersion, StringComparison.Ordinal));
            if (!string.Equals(mod.Version, normalizedModVersion, StringComparison.Ordinal)
                && exactVersion is null)
            {
                issues.Add(new CompatibilityValidationIssue(
                    "$.mod_version",
                    $"Версия \"{normalizedModVersion}\" модификации \"{normalizedModId}\" отсутствует в текущем каталоге."));
            }
        }

        var parseResult = _scenarioValidator.Parse(stored.ScenarioJson);
        if (!parseResult.Succeeded || parseResult.Scenario is null)
        {
            foreach (var issue in parseResult.Issues)
            {
                issues.Add(new CompatibilityValidationIssue(issue.Path, issue.Message));
            }
        }
        else
        {
            var scenario = parseResult.Scenario;
            if (!string.Equals(scenario.ModId, normalizedModId, StringComparison.Ordinal)
                || !string.Equals(scenario.ModId, stored.ModId, StringComparison.Ordinal))
            {
                issues.Add(new CompatibilityValidationIssue(
                    "$.mod_id",
                    "Сохранённый сценарий привязан к другой модификации."));
            }

            if (!string.Equals(scenario.ModVersion, normalizedModVersion, StringComparison.Ordinal)
                || !string.Equals(scenario.ModVersion, stored.ModVersion, StringComparison.Ordinal))
            {
                issues.Add(new CompatibilityValidationIssue(
                    "$.mod_version",
                    "Сохранённый сценарий привязан к другой версии модификации."));
            }

            if (!string.Equals(scenario.ScenarioId, stored.ScenarioId, StringComparison.Ordinal))
            {
                issues.Add(new CompatibilityValidationIssue(
                    "$.scenario_id",
                    "Идентификатор сохранённого сценария не совпадает с записью каталога."));
            }
        }

        string? downloadUrl = null;
        string? expectedSha256 = null;
        if (mod is not null && issues.Count == 0)
        {
            if (string.Equals(mod.Version, normalizedModVersion, StringComparison.Ordinal))
            {
                downloadUrl = NormalizeMetadataValue(mod.DownloadUrl)
                    ?? NormalizeMetadataValue(exactVersion?.DownloadUrl);
                expectedSha256 = NormalizeMetadataValue(mod.ExpectedSha256)
                    ?? NormalizeMetadataValue(exactVersion?.ExpectedSha256);
            }
            else if (exactVersion is not null)
            {
                downloadUrl = NormalizeMetadataValue(exactVersion.DownloadUrl);
                expectedSha256 = NormalizeMetadataValue(exactVersion.ExpectedSha256);
            }
        }

        await transaction.CommitAsync(cancellationToken);
        if (issues.Count > 0)
        {
            return new InstallTargetLookupResult(
                InstallScenarioLookupStatus.Invalid,
                normalizedModId,
                normalizedModVersion,
                mod?.Name,
                mod?.TrustStatus,
                null,
                null,
                null,
                issues);
        }

        return new InstallTargetLookupResult(
            InstallScenarioLookupStatus.Found,
            normalizedModId,
            normalizedModVersion,
            mod!.Name,
            mod.TrustStatus,
            downloadUrl,
            expectedSha256,
            parseResult.Scenario,
            []);
    }

    private static string? NormalizeMetadataValue(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static bool TryNormalizeRequestedValue(string? value, int maxLength, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl))
        {
            return false;
        }

        normalized = value.Trim();
        return normalized.Length > 0 && normalized.Length <= maxLength;
    }

    private static InstallTargetLookupResult Invalid(string path, string message)
    {
        return new InstallTargetLookupResult(
            InstallScenarioLookupStatus.Invalid,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            [new CompatibilityValidationIssue(path, message)]);
    }
}

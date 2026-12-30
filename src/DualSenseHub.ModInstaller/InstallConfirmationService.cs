using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModInstaller;

/// <summary>
/// Applies the confirmation policy for a ready installation plan. It only evaluates the user's
/// explicit decision and never modifies files, creates backups, or runs scenario actions.
/// </summary>
public sealed class InstallConfirmationService : IInstallConfirmationService
{
    public InstallConfirmationResult Confirm(
        InstallPlanResult planResult,
        InstallConfirmationDecision decision)
    {
        ArgumentNullException.ThrowIfNull(planResult);
        ArgumentNullException.ThrowIfNull(decision);
        if (!planResult.Succeeded || planResult.Plan is null)
        {
            return new InstallConfirmationResult(
                InstallConfirmationStatus.InvalidPlan,
                null,
                "План установки не готов; подтверждение невозможно, файлы не изменялись.");
        }

        var plan = planResult.Plan;
        if (!decision.ConfirmInstallation)
        {
            return new InstallConfirmationResult(
                InstallConfirmationStatus.InstallationNotConfirmed,
                plan,
                "Обычное подтверждение установки не получено; изменения файлов не выполнялись.");
        }

        if (plan.RequiresUnverifiedConfirmation && !decision.ConfirmUnverifiedCompatibility)
        {
            return new InstallConfirmationResult(
                InstallConfirmationStatus.UnverifiedWarningNotConfirmed,
                plan,
                "Для модификации со статусом Unverified требуется отдельное дополнительное подтверждение предупреждения; изменения файлов не выполнялись.");
        }

        var message = plan.RequiresUnverifiedConfirmation
            ? "Установка и дополнительное предупреждение Unverified подтверждены пользователем. Подтверждение само по себе не изменяет файлы."
            : "Установка подтверждена пользователем. Подтверждение само по себе не изменяет файлы.";
        return new InstallConfirmationResult(
            InstallConfirmationStatus.Confirmed,
            plan,
            message);
    }
}

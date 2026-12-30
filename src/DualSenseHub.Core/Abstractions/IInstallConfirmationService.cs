using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Abstractions;

/// <summary>
/// Evaluates explicit user confirmations for a ready installation plan. Ordinary confirmation is
/// required for every plan, and Unverified plans additionally require confirmation of the
/// unverified-compatibility warning. Confirmation only returns a decision; it never changes files.
/// </summary>
public interface IInstallConfirmationService
{
    InstallConfirmationResult Confirm(
        InstallPlanResult planResult,
        InstallConfirmationDecision decision);
}

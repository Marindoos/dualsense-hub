using DualSenseHub.Core.Abstractions;
using DualSenseHub.Core.Models;

namespace DualSenseHub.ModInstaller;

/// <summary>
/// Core-facing adapter around <see cref="InstallScenarioParser"/> for catalog import/read revalidation.
/// </summary>
public sealed class InstallScenarioValidator : IInstallScenarioValidator
{
    public InstallScenarioParseResult Parse(string? json)
    {
        return InstallScenarioParser.Parse(json);
    }
}

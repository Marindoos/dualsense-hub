using DualSenseHub.Core.Models;

namespace DualSenseHub.Core.Abstractions;

/// <summary>
/// Validates declarative install scenario JSON using the same strict rules on catalog import
/// and whenever a stored scenario is read back from the local application catalog.
/// </summary>
public interface IInstallScenarioValidator
{
    InstallScenarioParseResult Parse(string? json);
}

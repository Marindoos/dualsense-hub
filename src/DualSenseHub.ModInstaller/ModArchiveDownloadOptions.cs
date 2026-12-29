using DualSenseHub.Core.Models;

namespace DualSenseHub.ModInstaller;

/// <summary>
/// Options for safe archive acquisition. The download limit may be lowered (for example in tests
/// or restrictive configurations) but cannot exceed <see cref="ModArchiveContract.MaxDownloadBytes"/>.
/// </summary>
public sealed class ModArchiveDownloadOptions
{
    public string TemporaryRoot { get; init; } =
        Path.Combine(Path.GetTempPath(), "DualSenseHub", "ModInstaller");

    public long MaxDownloadBytes { get; init; } = ModArchiveContract.MaxDownloadBytes;

    /// <summary>Time allowed for each request (including redirects) to return response headers.</summary>
    public TimeSpan HeaderTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Maximum pause between two body reads; the total duration is not limited.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);
}

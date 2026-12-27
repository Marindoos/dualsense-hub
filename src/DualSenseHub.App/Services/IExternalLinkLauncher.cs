namespace DualSenseHub.App.Services;

/// <summary>
/// Opens an original external page (for example, a mod source page) in the user's browser.
/// Implementations must only accept absolute HTTP/HTTPS URLs and must not download files.
/// </summary>
public interface IExternalLinkLauncher
{
    /// <summary>
    /// Opens the supplied URL. Returns <see langword="false"/> when the URL is not an allowed
    /// external web link; transport/process failures may throw to the caller.
    /// </summary>
    bool TryOpen(string url);
}

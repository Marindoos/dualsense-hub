using System.Diagnostics;

namespace DualSenseHub.App.Services;

/// <summary>
/// Opens validated original mod source pages with the Windows shell.
/// This launcher never downloads or installs anything; it only asks the shell to open an HTTP(S) URL.
/// </summary>
public sealed class ExternalLinkLauncher : IExternalLinkLauncher
{
    public bool TryOpen(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var trimmed = url.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
        {
            UseShellExecute = true
        });
        return true;
    }
}

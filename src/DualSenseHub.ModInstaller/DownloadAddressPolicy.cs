using System.Net;
using System.Net.Sockets;

namespace DualSenseHub.ModInstaller;

/// <summary>Which addresses an archive may be downloaded from.</summary>
internal static class DownloadAddressPolicy
{
    private static readonly IPNetwork[] BlockedIPv4 = Parse(
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12",
        "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16", "198.18.0.0/15",
        "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/3");

    private static readonly IPNetwork GlobalUnicastIPv6 = IPNetwork.Parse("2000::/3");
    private static readonly IPNetwork Nat64 = IPNetwork.Parse("64:ff9b::/96");
    private static readonly IPNetwork[] BlockedIPv6 = Parse(
        "2001::/23", "2001:db8::/32", "2002::/16", "3fff::/20");

    public static bool IsAllowedUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var host = uri.IdnHost.TrimEnd('.');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Host names are checked again against the resolved addresses when connecting.
        return !IPAddress.TryParse(host, out var literal) || IsPublicAddress(literal);
    }

    public static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        else if (address.AddressFamily == AddressFamily.InterNetworkV6 && Nat64.Contains(address))
        {
            address = new IPAddress(address.GetAddressBytes().AsSpan(12));
        }

        return address.AddressFamily == AddressFamily.InterNetwork
            ? !BlockedIPv4.Any(network => network.Contains(address))
            : GlobalUnicastIPv6.Contains(address) && !BlockedIPv6.Any(network => network.Contains(address));
    }

    private static IPNetwork[] Parse(params string[] networks)
    {
        return networks.Select(IPNetwork.Parse).ToArray();
    }
}

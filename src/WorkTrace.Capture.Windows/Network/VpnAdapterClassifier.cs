using System.Net.NetworkInformation;

namespace WorkTrace.Capture.Windows.Networking;

/// <summary>Decides whether a network adapter is a VPN connection.</summary>
internal static class VpnAdapterClassifier
{
    // Virtual adapters that are never a VPN, matched against name and description.
    private static readonly string[] Excluded =
    [
        "loopback", "hyper-v", "vethernet", "wsl", "docker", "vmware", "virtualbox", "bluetooth",
        "teredo", "isatap", "6to4", "pseudo-interface", "kernel debug",
    ];

    // Well-known VPN client drivers, matched against the description (and the user-visible name).
    private static readonly string[] VpnDrivers =
    [
        "tap-windows", "tap-win32", "wintun", "wireguard", "openvpn",
        "fortinet", "forticlient",
        "anyconnect", "cisco secure client",
        "globalprotect", "pangp",
        "check point", "checkpoint",
        "sonicwall", "netextender",
        "ivanti", "pulse secure", "juniper networks virtual",
        "softether", "vpn client adapter",
        "vpn",
    ];

    /// <summary>
    /// Exclusions first; then PPP and tunnel interfaces (built-in IKEv2 / SSTP / L2TP connections are PPP) and
    /// adapters of well-known VPN drivers. The caller checks that the adapter is up.
    /// </summary>
    internal static bool IsVpn(string name, string description, NetworkInterfaceType type)
    {
        if (type == NetworkInterfaceType.Loopback)
        {
            return false;
        }

        if (ContainsAny(name, Excluded) || ContainsAny(description, Excluded))
        {
            return false;
        }

        if (type is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel)
        {
            return true;
        }

        return ContainsAny(description, VpnDrivers) || ContainsAny(name, VpnDrivers);
    }

    private static bool ContainsAny(string text, string[] needles)
    {
        foreach (var needle in needles)
        {
            if (text.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

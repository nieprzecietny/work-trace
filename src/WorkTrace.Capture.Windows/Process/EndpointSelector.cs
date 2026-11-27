using System.Net;
using System.Net.Sockets;

namespace WorkTrace.Capture.Windows.Processes;

/// <summary>Picks the remote endpoint that best represents a session from a process's established connections.</summary>
internal static class EndpointSelector
{
    /// <summary>
    /// Ignores loopback, unspecified and port-0 endpoints (local tunnels say nothing about the target).
    /// Prefers <paramref name="preferredPort"/> (3389 for RDP, 22 for SSH), then IPv4, then the lowest port, then
    /// the address text, so the choice is stable between ticks. Null when nothing qualifies.
    /// </summary>
    internal static (string Ip, int Port)? Select(IEnumerable<(IPAddress Address, int Port)> remotes, int preferredPort)
    {
        var best = remotes
            .Where(remote => remote.Port > 0 && !IPAddress.IsLoopback(remote.Address)
                && !remote.Address.Equals(IPAddress.Any) && !remote.Address.Equals(IPAddress.IPv6Any))
            .Select(remote => (Address: remote.Address.IsIPv4MappedToIPv6 ? remote.Address.MapToIPv4() : remote.Address, remote.Port))
            .OrderBy(remote => remote.Port == preferredPort ? 0 : 1)
            .ThenBy(remote => remote.Address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .ThenBy(remote => remote.Port)
            .ThenBy(remote => remote.Address.ToString(), StringComparer.Ordinal)
            .Select(remote => ((string Ip, int Port)?)(remote.Address.ToString(), remote.Port))
            .FirstOrDefault();
        return best;
    }
}

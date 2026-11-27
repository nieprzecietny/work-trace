using System.Net.NetworkInformation;
using WorkTrace.Capture.Windows.SystemNative;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Networking;

/// <summary>
/// Network context: <see cref="SignalSource.Vpn"/> for every connected VPN adapter and
/// <see cref="SignalSource.SmbShare"/> for every mapped drive / connected UNC resource and, best effort, every
/// active SMB connection. Context-only signals, window handle 0.
/// </summary>
public sealed class NetworkCollector : ICollector
{
    private readonly SmbConnectionQuery _smb = new();

    public string Name => "network";

    public TimeSpan Interval => TimeSpan.FromSeconds(30);

    public TimeSpan Timeout => TimeSpan.FromSeconds(8);

    public Task<IReadOnlyList<RawSignal>> CollectAsync(CollectContext context, CancellationToken ct) =>
        Task.Run(() => Collect(CollectBudget.For(Timeout, ct)), CancellationToken.None);

    private IReadOnlyList<RawSignal> Collect(CollectBudget budget)
    {
        var signals = new List<RawSignal>();
        CollectVpn(signals);

        var shares = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!budget.Expired)
        {
            foreach (var remote in SafeConnectedResources(budget))
            {
                AddShare(shares, remote);
            }
        }

        if (!budget.Expired)
        {
            foreach (var (server, share) in _smb.Query(budget))
            {
                if (!UncPath.IsIpcShare(share))
                {
                    AddShare(shares, $@"\\{server}\{share}");
                }
            }
        }

        foreach (var (root, host) in shares.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            signals.Add(new RawSignal
            {
                Source = SignalSource.SmbShare,
                Title = root,
                Attributes = new Dictionary<string, string>(2, StringComparer.Ordinal)
                {
                    [AttrKeys.Share] = root,
                    [AttrKeys.Host] = host,
                },
            });
        }

        return signals;
    }

    private static void CollectVpn(List<RawSignal> signals)
    {
        NetworkInterface[] adapters;
        try
        {
            adapters = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            return;
        }

        foreach (var adapter in adapters)
        {
            try
            {
                if (adapter.OperationalStatus != OperationalStatus.Up
                    || !VpnAdapterClassifier.IsVpn(adapter.Name, adapter.Description, adapter.NetworkInterfaceType))
                {
                    continue;
                }

                signals.Add(new RawSignal
                {
                    Source = SignalSource.Vpn,
                    Title = adapter.Description.Length == 0 || adapter.Description.Equals(adapter.Name, StringComparison.Ordinal)
                        ? adapter.Name
                        : $"{adapter.Name} ({adapter.Description})",
                    Attributes = new Dictionary<string, string>(1, StringComparer.Ordinal) { [AttrKeys.Adapter] = adapter.Name },
                });
            }
            catch (NetworkInformationException)
            {
                // Adapter vanished while we looked.
            }
        }
    }

    private static List<string> SafeConnectedResources(CollectBudget budget)
    {
        try
        {
            return NetworkResources.GetConnectedRemoteNames(budget);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return [];
        }
    }

    private static void AddShare(Dictionary<string, string> shares, string path)
    {
        if (UncPath.TryGetShareRoot(path, out var root, out var host) && !UncPath.IsIpcShare(root[(root.LastIndexOf('\\') + 1)..]))
        {
            shares.TryAdd(root, host);
        }
    }
}

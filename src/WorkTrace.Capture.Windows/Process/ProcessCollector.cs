using System.ComponentModel;
using WorkTrace.Capture.Windows.SystemNative;
using WorkTrace.Capture.Windows.TopLevel;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Processes;

/// <summary>
/// Presence-only <see cref="SignalSource.Ssh"/> signals (window handle 0) for ssh.exe and plink.exe processes that
/// own no application window, e.g. SSH sessions inside Windows Terminal tabs. Processes with their own window are
/// reported by <see cref="WindowCollector"/>.
/// </summary>
public sealed class ProcessCollector : ICollector
{
    private readonly RemoteSessionEnricher _remote;

    public ProcessCollector()
        : this(new RemoteSessionEnricher(new ProcessInfoCache()))
    {
    }

    internal ProcessCollector(RemoteSessionEnricher remote)
    {
        _remote = remote;
    }

    public string Name => "process";

    public TimeSpan Interval => TimeSpan.FromSeconds(15);

    public TimeSpan Timeout => TimeSpan.FromSeconds(5);

    public Task<IReadOnlyList<RawSignal>> CollectAsync(CollectContext context, CancellationToken ct) =>
        Task.Run(() => Collect(CollectBudget.For(Timeout, ct)), CancellationToken.None);

    internal static bool IsWatched(string processName) => processName is "ssh" or "plink";

    private IReadOnlyList<RawSignal> Collect(CollectBudget budget)
    {
        var candidates = FindCandidates();
        if (candidates.Count == 0 || budget.Expired)
        {
            return [];
        }

        var withWindow = TopLevelWindowEnumerator.Enumerate(budget).Select(window => window.ProcessId).ToHashSet();
        var items = new List<(ProcessIdentity Process, RemoteKind Kind)>();
        foreach (var (pid, name) in candidates)
        {
            if (withWindow.Contains(pid))
            {
                continue;
            }

            var process = _remote.Processes.Identify(pid) ?? new ProcessIdentity(pid, 0, name);
            items.Add((process with { Name = name }, RemoteKinds.Classify(name)));
        }

        if (items.Count == 0 || budget.Expired)
        {
            return [];
        }

        var details = _remote.Describe(items, budget);
        var signals = new List<RawSignal>(items.Count);
        foreach (var (process, _) in items)
        {
            var attributes = details.TryGetValue(process.Pid, out var found) ? found : new Dictionary<string, string>(StringComparer.Ordinal);
            signals.Add(new RawSignal
            {
                Source = SignalSource.Ssh,
                Process = process.Name,
                Title = attributes.TryGetValue(AttrKeys.CommandLine, out var commandLine) ? commandLine : process.Name,
                WindowHandle = 0,
                Attributes = attributes,
            });
        }

        return signals;
    }

    private static List<(int Pid, string Name)> FindCandidates()
    {
        var result = new List<(int, string)>();
        System.Diagnostics.Process[] all;
        try
        {
            all = System.Diagnostics.Process.GetProcesses();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return result;
        }

        foreach (var process in all)
        {
            try
            {
                var name = process.ProcessName.ToLowerInvariant();
                if (IsWatched(name))
                {
                    result.Add((process.Id, name));
                }
            }
            catch (InvalidOperationException)
            {
                // Exited while we looked.
            }
            finally
            {
                process.Dispose();
            }
        }

        return result;
    }
}

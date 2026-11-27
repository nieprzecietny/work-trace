using WorkTrace.Capture.Windows.Processes;
using WorkTrace.Capture.Windows.SystemNative;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.TopLevel;

/// <summary>
/// One <see cref="SignalSource.Window"/> signal per visible application window (browsers and terminals included;
/// normalization happens downstream), plus a more specific <see cref="SignalSource.Rdp"/> or
/// <see cref="SignalSource.Ssh"/> signal on the same handle for mstsc, PuTTY, KiTTY, plink and ssh windows.
/// </summary>
public sealed class WindowCollector : ICollector
{
    private const string FrameHostProcess = "applicationframehost";

    private readonly RemoteSessionEnricher _remote;

    public WindowCollector()
        : this(new RemoteSessionEnricher(new ProcessInfoCache()))
    {
    }

    internal WindowCollector(RemoteSessionEnricher remote)
    {
        _remote = remote;
    }

    public string Name => "windows";

    public TimeSpan Interval => TimeSpan.FromSeconds(3);

    public TimeSpan Timeout => TimeSpan.FromSeconds(2);

    public Task<IReadOnlyList<RawSignal>> CollectAsync(CollectContext context, CancellationToken ct) =>
        Task.Run(() => Collect(CollectBudget.For(Timeout, ct)), CancellationToken.None);

    private IReadOnlyList<RawSignal> Collect(CollectBudget budget)
    {
        var windows = TopLevelWindowEnumerator.Enumerate(budget);
        var signals = new List<RawSignal>(windows.Count + 4);
        var identities = new Dictionary<int, ProcessIdentity?>();
        var remoteWindows = new List<(TopLevelWindow Window, ProcessIdentity Process, RemoteKind Kind)>();

        foreach (var window in windows)
        {
            if (budget.Expired)
            {
                break;
            }

            var process = Identify(window.ProcessId, identities);
            if (process is { Name: FrameHostProcess } && FindHostedApp(window, identities) is { } hosted)
            {
                process = hosted;
            }

            var name = process?.Name ?? "";
            signals.Add(new RawSignal
            {
                Source = SignalSource.Window,
                Process = name,
                Title = window.Title,
                WindowHandle = window.Handle,
                Attributes = new Dictionary<string, string>(1, StringComparer.Ordinal) { [AttrKeys.WindowClass] = window.ClassName },
            });

            if (process is { } known && RemoteKinds.Classify(name) is not RemoteKind.None and var kind)
            {
                remoteWindows.Add((window, known, kind));
            }
        }

        if (remoteWindows.Count > 0)
        {
            var distinct = remoteWindows
                .GroupBy(item => item.Process.Pid)
                .Select(group => (group.First().Process, group.First().Kind))
                .ToList();
            var details = _remote.Describe(distinct, budget);

            foreach (var (window, process, kind) in remoteWindows)
            {
                var attributes = details.TryGetValue(process.Pid, out var found)
                    ? new Dictionary<string, string>(found, StringComparer.Ordinal)
                    : new Dictionary<string, string>(StringComparer.Ordinal);
                attributes[AttrKeys.WindowClass] = window.ClassName;
                signals.Add(new RawSignal
                {
                    Source = RemoteKinds.SourceOf(kind),
                    Process = process.Name,
                    Title = window.Title,
                    WindowHandle = window.Handle,
                    Attributes = attributes,
                });
            }
        }

        return signals;
    }

    private ProcessIdentity? Identify(int pid, Dictionary<int, ProcessIdentity?> identities)
    {
        if (!identities.TryGetValue(pid, out var identity))
        {
            identity = _remote.Processes.Identify(pid);
            identities[pid] = identity;
        }

        return identity;
    }

    /// <summary>
    /// UWP / WinUI apps live in an ApplicationFrameHost frame; the real app owns a CoreWindow child. When the app is
    /// suspended the child is detached and the frame host stays the best answer.
    /// </summary>
    private ProcessIdentity? FindHostedApp(TopLevelWindow frame, Dictionary<int, ProcessIdentity?> identities)
    {
        foreach (var child in SysUser32.EnumChildren(frame.Handle))
        {
            var pid = SysUser32.GetProcessId(child);
            if (pid > 0 && pid != frame.ProcessId && Identify(pid, identities) is { } hosted)
            {
                return hosted;
            }
        }

        return null;
    }
}

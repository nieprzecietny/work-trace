using System.Collections.Frozen;
using System.Diagnostics;
using WorkTrace.Capture.Windows.Browser;
using WorkTrace.Capture.Windows.Uia;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Terminal;

/// <summary>
/// One <see cref="SignalSource.TerminalTab"/> signal per Windows Terminal tab (the selected tab is active) and one per
/// classic console window. Windows Terminal tabs are read through UI Automation on a dedicated worker, cached per
/// window and refreshed every run for the foreground window and at most every 30 s otherwise.
/// </summary>
internal sealed class TerminalCollector : ICollector, IDisposable
{
    internal const string WindowsTerminalClass = "CASCADIA_HOSTING_WINDOW_CLASS";
    internal const string ConsoleClass = "ConsoleWindowClass";
    private static readonly TimeSpan TabRefreshInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan SafetyMargin = TimeSpan.FromMilliseconds(250);
    private static readonly TabStripScanOptions ScanOptions = new(ReadAddress: false, MaxNodes: 1500);

    private readonly ComWorker<UiaSession> _worker = UiaSession.CreateWorker("terminal");
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly Dictionary<nint, (List<UiaTab> Tabs, long ScannedAt)> _tabs = [];
    private IReadOnlyList<RawSignal> _last = [];

    public string Name => "terminal";

    public TimeSpan Interval => TimeSpan.FromSeconds(5);

    public TimeSpan Timeout => TimeSpan.FromSeconds(3);

    public async Task<IReadOnlyList<RawSignal>> CollectAsync(CollectContext context, CancellationToken ct)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)((Timeout - SafetyMargin).TotalSeconds * Stopwatch.Frequency);
        try
        {
            if (!await _runGate.WaitAsync(Timeout - SafetyMargin, ct).ConfigureAwait(false))
            {
                return _last;
            }
        }
        catch (OperationCanceledException)
        {
            return _last;
        }

        try
        {
            _last = await CollectCoreAsync(context, deadline, ct).ConfigureAwait(false);
            return _last;
        }
        catch (Exception)
        {
            return _last;
        }
        finally
        {
            _runGate.Release();
        }
    }

    public void Dispose()
    {
        _worker.Dispose();
        _runGate.Dispose();
    }

    private async Task<IReadOnlyList<RawSignal>> CollectCoreAsync(CollectContext context, long deadline, CancellationToken ct)
    {
        var processes = ProcessTable.Capture();
        var windows = TopLevelWindows.Find(className => className is WindowsTerminalClass or ConsoleClass, processes)
            .OrderByDescending(window => window.Handle == context.ForegroundWindow)
            .ToList();

        var live = windows.Select(window => window.Handle).ToHashSet();
        foreach (var stale in _tabs.Keys.Where(handle => !live.Contains(handle)).ToList())
        {
            _tabs.Remove(stale);
        }

        var signals = new List<RawSignal>();
        foreach (var window in windows)
        {
            if (window.ClassName == ConsoleClass)
            {
                signals.Add(Signal(window, ConsoleProcessName(window, processes), window.Title, isActive: true));
                continue;
            }

            var now = Stopwatch.GetTimestamp();
            var cached = _tabs.TryGetValue(window.Handle, out var entry);
            var stale = !cached || Stopwatch.GetElapsedTime(entry.ScannedAt, now) >= TabRefreshInterval;
            if ((window.Handle == context.ForegroundWindow || stale) && now < deadline && !ct.IsCancellationRequested)
            {
                var budget = TimeSpan.FromTicks(Math.Min(ScanTimeout.Ticks, Stopwatch.GetElapsedTime(now, deadline).Ticks));
                var scan = await _worker.RunAsync(
                    session => TabStripScanner.Scan(session, window.Handle, ScanOptions), budget, ct).ConfigureAwait(false);
                if (scan is { Ok: true, Value: { } result })
                {
                    entry = ([.. result.Tabs], Stopwatch.GetTimestamp());
                    _tabs[window.Handle] = entry;
                    cached = true;
                }
            }

            var tabs = cached ? entry.Tabs : [];
            var process = window.ProcessName.Length > 0 ? window.ProcessName : "windowsterminal";
            if (tabs.Count == 0)
            {
                signals.Add(Signal(window, process, window.Title, isActive: true));
                continue;
            }

            // The window title is the active tab's title; it is fresher than a cached selection.
            var names = tabs.Select(tab => tab.Name).ToList();
            var active = BrowserTitles.MatchTab(names, window.Title.Trim());
            if (active < 0)
            {
                active = tabs.FindIndex(tab => tab.IsSelected);
            }

            for (var i = 0; i < tabs.Count; i++)
            {
                signals.Add(Signal(window, process, names[i], isActive: i == active));
            }
        }

        return signals;
    }

    /// <summary>
    /// A console window belongs to conhost; report the shell that owns the console (conhost's parent) instead.
    /// </summary>
    internal static string ConsoleProcessName(TopLevelWindow window, ProcessTable processes)
    {
        var name = window.ProcessName;
        if (name is "conhost" or "openconsole"
            && processes.TryGet(window.ProcessId, out var host)
            && processes.TryGet(host.ParentProcessId, out var parent)
            && parent.Name.Length > 0)
        {
            return parent.Name;
        }

        return name.Length > 0 ? name : "conhost";
    }

    private static RawSignal Signal(TopLevelWindow window, string process, string title, bool isActive) => new()
    {
        Source = SignalSource.TerminalTab,
        Process = process,
        Title = title,
        WindowHandle = window.Handle,
        IsActiveInWindow = isActive,
        Attributes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AttrKeys.App] = window.ClassName == ConsoleClass ? "console" : "windowsterminal",
            [AttrKeys.WindowClass] = window.ClassName,
        }.ToFrozenDictionary(StringComparer.Ordinal),
    };
}

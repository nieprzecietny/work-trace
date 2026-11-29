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
/// <remarks>
/// A <c>cmd</c> console also reports the folder it works in (<see cref="AttrKeys.Path"/>), read from the shell
/// process, so tabs that all show "cmd.exe" can be told apart. This is done only where the shell behind the title
/// is certain: a classic console window, or a Windows Terminal process with one window, one tab and one session.
/// With several tabs the terminal does not say which shell belongs to which tab; there the folder has to come
/// from the tab title (a prompt that writes it there).
/// </remarks>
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
                var shell = ConsoleShell(window, processes);
                signals.Add(Signal(window, shell.Name, window.Title, isActive: true,
                    WorkingDirectoryOf(shell, ProcessWorkingDirectory.TryRead)));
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
            var onlyWindowOfItsProcess = windows.Count(other => other.ProcessId == window.ProcessId) == 1;
            var directory = onlyWindowOfItsProcess && tabs.Count <= 1 && SingleSession(window.ProcessId, processes) is { } session
                ? WorkingDirectoryOf(session, ProcessWorkingDirectory.TryRead)
                : null;
            if (tabs.Count == 0)
            {
                signals.Add(Signal(window, process, window.Title, isActive: true, directory));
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
                signals.Add(Signal(window, process, names[i], isActive: i == active, directory));
            }
        }

        return signals;
    }

    /// <summary>
    /// A console window belongs to conhost; report the shell that owns the console (conhost's parent) instead.
    /// </summary>
    internal static string ConsoleProcessName(TopLevelWindow window, ProcessTable processes) => ConsoleShell(window, processes).Name;

    /// <summary>The shell behind a classic console window: the parent of conhost, else the window's own process.</summary>
    internal static ProcessEntry ConsoleShell(TopLevelWindow window, ProcessTable processes)
    {
        var name = window.ProcessName;
        if (name is "conhost" or "openconsole"
            && processes.TryGet(window.ProcessId, out var host)
            && processes.TryGet(host.ParentProcessId, out var parent)
            && parent.Name.Length > 0)
        {
            return parent;
        }

        return new ProcessEntry(window.ProcessId, 0, name.Length > 0 ? name : "conhost");
    }

    /// <summary>
    /// The one session of a terminal process: its only child that is not a console host. Null when there are none
    /// or several, because then nothing says which session a tab shows.
    /// </summary>
    internal static ProcessEntry? SingleSession(int terminalProcessId, ProcessTable processes)
    {
        ProcessEntry? found = null;
        foreach (var child in processes.ChildrenOf(terminalProcessId))
        {
            if (child.Name is "openconsole" or "conhost")
            {
                continue;
            }

            if (found is not null)
            {
                return null;
            }

            found = child;
        }

        return found;
    }

    /// <summary>
    /// The folder a shell works in, when that is reliable and says something about the work. Only <c>cmd</c>
    /// keeps its process directory in step with "cd"; PowerShell keeps its own location, so its process directory
    /// is where it was started and would mislead.
    /// </summary>
    internal static string? WorkingDirectoryOf(ProcessEntry shell, Func<int, string?> read)
    {
        if (shell.Name != "cmd" || shell.ProcessId <= 0)
        {
            return null;
        }

        return read(shell.ProcessId) is { } directory && ProcessWorkingDirectory.IsInformative(directory) ? directory : null;
    }

    private static RawSignal Signal(TopLevelWindow window, string process, string title, bool isActive, string? directory = null)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AttrKeys.App] = window.ClassName == ConsoleClass ? "console" : "windowsterminal",
            [AttrKeys.WindowClass] = window.ClassName,
        };
        if (directory is not null)
        {
            attributes[AttrKeys.Path] = directory;
        }

        return new RawSignal
        {
            Source = SignalSource.TerminalTab,
            Process = process,
            Title = title,
            WindowHandle = window.Handle,
            IsActiveInWindow = isActive,
            Attributes = attributes.ToFrozenDictionary(StringComparer.Ordinal),
        };
    }
}

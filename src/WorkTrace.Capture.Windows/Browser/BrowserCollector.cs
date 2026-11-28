using System.Collections.Frozen;
using System.Diagnostics;
using WorkTrace.Capture.Windows.Uia;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Browser;

/// <summary>
/// Browser tabs of Chromium browsers (Chrome, Edge, Brave, Vivaldi, Opera) and Firefox, one
/// <see cref="SignalSource.BrowserTab"/> signal per tab. The address can only be read for the active tab of the
/// foreground window; it is remembered per tab (in memory) so the tab keeps the same identity, and stays subject
/// to the domain privacy rules, after it moves to the background. A tab whose address was never seen is not
/// reported, with one exception: the focused tab of a window whose address bar could never be read (a browser
/// that does not expose it), which is reported by title so its time is still accounted for.
/// Private windows are recognised from the window title (and, as a safety net, from private-only toolbar buttons)
/// and produce a single content-free signal; their tabs are not read.
/// UI Automation runs on a dedicated worker with timeouts. Tab lists are cached per window and refreshed at most
/// every <see cref="TabRefreshInterval"/>, except for the foreground window, which is scanned on every run.
/// </summary>
internal sealed class BrowserCollector : ICollector, IDisposable
{
    internal static readonly TimeSpan TabRefreshInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan EmptyRetryInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FirstContactRetryDelay = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SafetyMargin = TimeSpan.FromMilliseconds(250);

    private readonly ComWorker<UiaSession> _worker = UiaSession.CreateWorker("browser");
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly Dictionary<nint, WindowState> _windows = [];
    private IReadOnlyList<RawSignal> _last = [];

    public string Name => "browser";

    public TimeSpan Interval => TimeSpan.FromSeconds(5);

    public TimeSpan Timeout => TimeSpan.FromSeconds(4);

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
            var result = await CollectCoreAsync(context, deadline, ct).ConfigureAwait(false);
            _last = result;
            return result;
        }
        catch (Exception)
        {
            // Ordinary failures (windows closing, automation unavailable, cancellation): return what was last known.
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
        var windows = TopLevelWindows.Find(BrowserCatalog.IsBrowserWindowClass, processes)
            .Select(window => (Window: window, Browser: BrowserCatalog.Find(window.ProcessName, window.ClassName)))
            .Where(pair => pair.Browser is not null && pair.Window.Title.Length > 0)
            .OrderByDescending(pair => pair.Window.Handle == context.ForegroundWindow)
            .ToList();

        var live = windows.Select(pair => pair.Window.Handle).ToHashSet();
        foreach (var stale in _windows.Keys.Where(handle => !live.Contains(handle)).ToList())
        {
            _windows.Remove(stale);
        }

        var signals = new List<RawSignal>();
        foreach (var (window, browser) in windows)
        {
            var isForeground = window.Handle == context.ForegroundWindow;
            if (!_windows.TryGetValue(window.Handle, out var state))
            {
                state = new WindowState();
                _windows[window.Handle] = state;
            }

            if (state.PrivateIndicator || BrowserTitles.IsPrivateTitle(window.Title))
            {
                state.Forget();
                signals.Add(PrivateSignal(window));
                continue;
            }

            var now = Stopwatch.GetTimestamp();
            // An empty tab list is retried sooner: Chromium builds its accessibility tree only after the first
            // UI Automation contact, so the first scan of a new instance often sees no tabs.
            var refreshAfter = state.Tabs is { Count: 0 } ? EmptyRetryInterval : TabRefreshInterval;
            var stale = state.Tabs is null || Stopwatch.GetElapsedTime(state.ScannedAt, now) >= refreshAfter;
            if ((isForeground || stale) && now < deadline && !ct.IsCancellationRequested)
            {
                var options = new TabStripScanOptions(ReadAddress: isForeground, BrowserTitles.IsPrivateIndicatorName);
                var scan = await ScanAsync(window, options, deadline, ct).ConfigureAwait(false);
                if (scan is { Ok: true, Value.Tabs.Count: 0 } && state.Tabs is null
                    && Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), deadline) > FirstContactRetryDelay + ScanTimeout)
                {
                    // First contact with this window: give Chromium a moment to build its tree, then look once more.
                    await Task.Delay(FirstContactRetryDelay, ct).ConfigureAwait(false);
                    scan = await ScanAsync(window, options, deadline, ct).ConfigureAwait(false);
                }

                if (scan is { Ok: true, Value: { } result })
                {
                    if (result.PrivateIndicator)
                    {
                        state.Forget();
                        state.PrivateIndicator = true;
                        signals.Add(PrivateSignal(window));
                        continue;
                    }

                    state.Apply(result, window, browser!, isForeground);
                }
            }

            if (!state.Verified)
            {
                // Fail safe: Chrome's Incognito windows carry no marker in their title, so a window counts as
                // private until one scan has seen its populated UI tree without a private-window indicator.
                signals.Add(PrivateSignal(window));
                continue;
            }

            signals.AddRange(BuildSignals(window, browser!, state, isForeground));
        }

        return signals;
    }

    private Task<WorkResult<TabStripScan>> ScanAsync(TopLevelWindow window, TabStripScanOptions options, long deadline, CancellationToken ct)
    {
        var remaining = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), deadline);
        var budget = remaining < ScanTimeout ? remaining : ScanTimeout;
        return _worker.RunAsync(session => TabStripScanner.Scan(session, window.Handle, options), budget, ct);
    }

    private static RawSignal PrivateSignal(TopLevelWindow window) => new()
    {
        Source = SignalSource.BrowserTab,
        Process = window.ProcessName,
        Title = "",
        WindowHandle = window.Handle,
        IsActiveInWindow = true,
        IsPrivateWindow = true,
    };

    internal static List<RawSignal> BuildSignals(TopLevelWindow window, BrowserInfo browser, WindowState state, bool isForeground)
    {
        var derived = BrowserTitles.DeriveActiveTitle(window.Title, browser, state.Profile);
        var names = state.Tabs?.Select(tab => tab.Name).ToList() ?? [];
        var active = BrowserTitles.MatchTab(names, derived);
        var substitute = false;
        if (active < 0)
        {
            // The cached list does not know the page the window title shows (page title changed or a tab switch
            // since the last scan): report the title's page as the active tab in place of the selected one.
            active = state.Tabs?.FindIndex(tab => tab.IsSelected) ?? -1;
            substitute = derived.Length > 0;
            if (active < 0 && substitute)
            {
                names.Add(derived);
                active = names.Count - 1;
            }
        }

        var activeName = substitute ? derived : active >= 0 ? names[active] : "";
        var signals = new List<RawSignal>(names.Count);
        for (var i = 0; i < names.Count; i++)
        {
            var isActive = i == active;
            var title = isActive ? activeName : names[i];
            var url = state.UrlOf(title);
            if (url is null && !(isActive && isForeground && !state.AddressEverRead))
            {
                // Address unknown: without a domain the privacy rules cannot judge the tab, so it is not reported.
                continue;
            }

            var attributes = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [AttrKeys.App] = window.ProcessName,
                [AttrKeys.WindowClass] = window.ClassName,
            };
            if (url is not null)
            {
                attributes[AttrKeys.Url] = url;
            }

            signals.Add(new RawSignal
            {
                Source = SignalSource.BrowserTab,
                Process = window.ProcessName,
                Title = title,
                WindowHandle = window.Handle,
                IsActiveInWindow = isActive,
                Attributes = attributes.ToFrozenDictionary(StringComparer.Ordinal),
            });
        }

        return signals;
    }

    /// <summary>Per-window cache. Holds raw content in memory only.</summary>
    internal sealed class WindowState
    {
        private readonly Dictionary<string, string> _knownUrls = new(StringComparer.Ordinal);

        public List<UiaTab>? Tabs { get; private set; }
        public long ScannedAt { get; private set; }
        public string? Profile { get; private set; }
        public string? Url { get; private set; }
        /// <summary>Name of the active tab at the time <see cref="Url"/> was read.</summary>
        public string? UrlTabName { get; private set; }
        public bool PrivateIndicator { get; set; }

        /// <summary>A scan saw the window's populated UI tree (tabs or a toolbar) and no private-window indicator.</summary>
        public bool Verified { get; private set; }

        /// <summary>The address bar of this window was read at least once, so a missing address means "not seen yet".</summary>
        public bool AddressEverRead { get; private set; }

        /// <summary>The address last seen for the tab with this name, or null when it was never the active foreground tab.</summary>
        public string? UrlOf(string tabName) => _knownUrls.GetValueOrDefault(tabName);

        public void Forget()
        {
            Tabs = null;
            Url = null;
            UrlTabName = null;
            Profile = null;
            _knownUrls.Clear();
        }

        public void Apply(TabStripScan scan, TopLevelWindow window, BrowserInfo browser, bool addressRead)
        {
            Tabs = [.. scan.Tabs.Select(tab => tab with { Name = BrowserTitles.CleanTabName(tab.Name) })];
            ScannedAt = Stopwatch.GetTimestamp();
            Verified |= !scan.PrivateIndicator && (scan.Tabs.Count > 0 || scan.SawToolBar);

            var brandStripped = BrowserTitles.StripBrand(window.Title, browser);
            var selected = Tabs.FindIndex(tab => tab.IsSelected);
            if (selected >= 0)
            {
                Profile = BrowserTitles.LearnProfile(brandStripped, Tabs[selected].Name) ?? Profile;
            }

            if (addressRead)
            {
                var derived = BrowserTitles.DeriveActiveTitle(window.Title, browser, Profile);
                var active = BrowserTitles.MatchTab(Tabs.Select(tab => tab.Name).ToList(), derived);
                if (active < 0)
                {
                    active = selected;
                }

                Url = BrowserTitles.NormalizeAddress(scan.Address);
                UrlTabName = Url is null ? null : active >= 0 ? Tabs[active].Name : derived;
                if (Url is not null && UrlTabName is { Length: > 0 })
                {
                    _knownUrls[UrlTabName] = Url;
                    AddressEverRead = true;
                }
            }

            // Forget addresses of tabs that no longer exist (closed, or navigated to a page with another title).
            foreach (var name in _knownUrls.Keys.Where(name => name != UrlTabName && !Tabs.Exists(tab => tab.Name == name)).ToList())
            {
                _knownUrls.Remove(name);
            }
        }
    }
}

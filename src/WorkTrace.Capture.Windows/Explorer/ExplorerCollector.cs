using System.Collections.Frozen;
using WorkTrace.Capture.Windows.Uia;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Explorer;

/// <summary>
/// One <see cref="SignalSource.ExplorerPath"/> signal per Explorer window or tab with its folder (local or UNC),
/// read through the Shell automation object on a dedicated STA worker. Non-file-system locations are skipped.
/// On tabbed Explorer the visible tab is the active one.
/// </summary>
internal sealed class ExplorerCollector : ICollector, IDisposable
{
    internal const string ExplorerWindowClass = "CabinetWClass";
    internal const string TabWindowClass = "ShellTabWindowClass";
    private static readonly TimeSpan SafetyMargin = TimeSpan.FromMilliseconds(250);

    private readonly ComWorker<object> _worker = new("explorer", ApartmentState.STA, () => new object());

    public string Name => "explorer";

    public TimeSpan Interval => TimeSpan.FromSeconds(10);

    public TimeSpan Timeout => TimeSpan.FromSeconds(4);

    public async Task<IReadOnlyList<RawSignal>> CollectAsync(CollectContext context, CancellationToken ct)
    {
        try
        {
            var result = await _worker.RunAsync(_ => ShellFolders.GetViews(), Timeout - SafetyMargin, ct).ConfigureAwait(false);
            if (result is not { Ok: true, Value: { } views })
            {
                return [];
            }

            var processes = ProcessTable.Capture();
            var entries = new List<ExplorerTab>();
            foreach (var view in views)
            {
                var root = UiNative.GetAncestor(view.BrowserWindow, UiNative.GaRoot);
                if (root == 0 || !UiNative.IsWindow(root) || UiNative.GetClassName(root) != ExplorerWindowClass)
                {
                    continue;
                }

                var isTabWindow = view.BrowserWindow != root;
                entries.Add(new ExplorerTab(
                    root,
                    view.Path,
                    IsTabWindow: isTabWindow,
                    Visible: isTabWindow && UiNative.IsWindowVisible(view.BrowserWindow),
                    FirstInZOrder: isTabWindow && UiNative.FindWindowEx(root, 0, TabWindowClass, null) == view.BrowserWindow));
            }

            return BuildSignals(entries, root =>
            {
                UiNative.GetWindowThreadProcessId(root, out var processId);
                return (processes.NameOf((int)processId), UiNative.GetWindowText(root));
            });
        }
        catch (Exception)
        {
            return [];
        }
    }

    public void Dispose() => _worker.Dispose();

    /// <param name="Root">Top-level Explorer window.</param>
    /// <param name="Path">Folder path.</param>
    /// <param name="IsTabWindow">The shell browser has its own tab window inside the top-level window.</param>
    /// <param name="Visible">The tab window is visible (inactive tabs are hidden).</param>
    /// <param name="FirstInZOrder">The tab window is the topmost tab window of its frame.</param>
    internal readonly record struct ExplorerTab(nint Root, string Path, bool IsTabWindow = false, bool Visible = false, bool FirstInZOrder = false);

    /// <summary>
    /// Builds the signals; within each top-level window exactly one entry is active: the only visible tab, else the
    /// topmost tab window, else the tab whose folder name equals the window title, else the first.
    /// </summary>
    internal static IReadOnlyList<RawSignal> BuildSignals(IReadOnlyList<ExplorerTab> entries, Func<nint, (string Process, string Title)> describe)
    {
        var signals = new List<RawSignal>();
        foreach (var group in entries.GroupBy(entry => entry.Root))
        {
            var tabs = group.ToList();
            var (process, title) = describe(group.Key);
            var active = tabs.Count(tab => tab.Visible) == 1 ? tabs.FindIndex(tab => tab.Visible) : -1;
            if (active < 0)
            {
                active = tabs.FindIndex(tab => tab.FirstInZOrder);
            }

            if (active < 0)
            {
                active = tabs.FindIndex(tab => FolderName(tab.Path).Equals(title.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            if (active < 0)
            {
                active = 0;
            }

            for (var i = 0; i < tabs.Count; i++)
            {
                var attributes = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [AttrKeys.App] = "explorer",
                    [AttrKeys.Path] = tabs[i].Path,
                };
                if (FileUrls.UncRoot(tabs[i].Path) is { } share)
                {
                    attributes[AttrKeys.Share] = share;
                }

                signals.Add(new RawSignal
                {
                    Source = SignalSource.ExplorerPath,
                    Process = process.Length > 0 ? process : "explorer",
                    Title = tabs[i].Path,
                    WindowHandle = group.Key,
                    IsActiveInWindow = i == active,
                    Attributes = attributes.ToFrozenDictionary(StringComparer.Ordinal),
                });
            }
        }

        return signals;
    }

    /// <summary>"C:\a\b" -> "b"; "C:\" -> "C:\"; "\\server\share" -> "share".</summary>
    internal static string FolderName(string path)
    {
        var trimmed = path.TrimEnd('\\');
        var name = trimmed[(trimmed.LastIndexOf('\\') + 1)..];
        return name.Length > 0 && !name.EndsWith(':') ? name : path;
    }
}

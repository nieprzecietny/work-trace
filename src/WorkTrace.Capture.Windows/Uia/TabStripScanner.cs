using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace WorkTrace.Capture.Windows.Uia;

/// <summary>A tab item seen through UI Automation. Name is raw content: in-memory only.</summary>
internal readonly record struct UiaTab(string Name, bool IsSelected);

/// <summary>What one scan of a tabbed window found. Content is raw: in-memory only.</summary>
/// <param name="SawToolBar">The walk reached a toolbar, i.e. the window's own UI tree was populated.</param>
internal sealed record TabStripScan(IReadOnlyList<UiaTab> Tabs, string? Address, bool PrivateIndicator, bool SawToolBar = false)
{
    public static TabStripScan PrivateWindow { get; } = new([], null, true, true);
}

internal sealed record TabStripScanOptions(
    bool ReadAddress,
    Func<string, bool>? IsPrivateIndicatorName = null,
    int MaxNodes = 2500,
    int MaxDepth = 40);

/// <summary>
/// Breadth-first walk over a top-level window's UI Automation tree that collects tab items and, optionally, the
/// value of the first edit box inside a toolbar (a browser's address bar). Web content (Document subtrees) and the
/// insides of tabs, buttons and edits are never expanded, which keeps the walk small and keeps page content out.
/// Must run on a <see cref="ComWorker{TState}"/> UIA thread.
/// </summary>
internal static class TabStripScanner
{
    private static readonly HashSet<ControlType> NotExpanded =
    [
        ControlType.Document, ControlType.TabItem, ControlType.Edit, ControlType.Button, ControlType.Text,
        ControlType.Image, ControlType.Hyperlink, ControlType.CheckBox, ControlType.MenuItem, ControlType.SplitButton,
        ControlType.ComboBox, ControlType.ScrollBar, ControlType.Slider, ControlType.ProgressBar, ControlType.TreeItem,
    ];

    public static TabStripScan Scan(UiaSession session, nint windowHandle, TabStripScanOptions options)
    {
        var automation = session.Automation;
        var root = automation.FromHandle(windowHandle);

        var request = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
        request.Add(automation.PropertyLibrary.Element.ControlType);
        request.Add(automation.PropertyLibrary.Element.Name);
        request.Add(automation.PatternLibrary.SelectionItemPattern);
        request.Add(automation.PropertyLibrary.SelectionItem.IsSelected);

        var tabs = new List<UiaTab>();
        AutomationElement? addressBar = null;
        var privateIndicator = false;
        var sawToolBar = false;

        using (request.Activate())
        {
            var queue = new Queue<(AutomationElement Element, int Depth, bool InToolBar)>();
            queue.Enqueue((root, 0, false));
            var visited = 0;

            while (queue.Count > 0 && visited < options.MaxNodes)
            {
                var (element, depth, inToolBar) = queue.Dequeue();
                AutomationElement[] children;
                try
                {
                    children = element.FindAllChildren();
                }
                catch (Exception) when (depth > 0)
                {
                    // A subtree that disappeared while walking: skip it, keep the rest.
                    continue;
                }

                foreach (var child in children)
                {
                    visited++;
                    if (!child.Properties.ControlType.TryGetValue(out var controlType))
                    {
                        continue;
                    }

                    switch (controlType)
                    {
                        case ControlType.ToolBar:
                            sawToolBar = true;
                            break;
                        case ControlType.TabItem:
                            var name = child.Properties.Name.ValueOrDefault ?? "";
                            var selected = child.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault ?? false;
                            tabs.Add(new UiaTab(name, selected));
                            break;
                        case ControlType.Edit when inToolBar && options.ReadAddress && addressBar is null:
                            addressBar = child;
                            break;
                        case ControlType.Button or ControlType.SplitButton or ControlType.MenuItem
                            when options.IsPrivateIndicatorName is { } isPrivate
                                && isPrivate(child.Properties.Name.ValueOrDefault ?? ""):
                            privateIndicator = true;
                            break;
                    }

                    if (privateIndicator)
                    {
                        return TabStripScan.PrivateWindow;
                    }

                    if (depth + 1 < options.MaxDepth && !NotExpanded.Contains(controlType))
                    {
                        queue.Enqueue((child, depth + 1, inToolBar || controlType == ControlType.ToolBar));
                    }
                }
            }
        }

        string? address = null;
        if (addressBar is not null)
        {
            try
            {
                address = addressBar.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault;
            }
            catch (Exception)
            {
                address = null;
            }
        }

        return new TabStripScan(tabs, string.IsNullOrWhiteSpace(address) ? null : address, false, sawToolBar);
    }
}

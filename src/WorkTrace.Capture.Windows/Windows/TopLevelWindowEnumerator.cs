using System.Collections.Frozen;
using WorkTrace.Capture.Windows.SystemNative;

namespace WorkTrace.Capture.Windows.TopLevel;

/// <summary>A visible application window as seen by the system collectors. In-memory only.</summary>
internal readonly record struct TopLevelWindow(nint Handle, int ProcessId, string Title, string ClassName);

/// <summary>Enumerates visible, non-cloaked, titled, unowned application windows (no tool windows, no popups).</summary>
internal static class TopLevelWindowEnumerator
{
    private static readonly FrozenSet<string> ShellClasses = new[]
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
    }.ToFrozenSet(StringComparer.Ordinal);

    internal static List<TopLevelWindow> Enumerate(CollectBudget budget)
    {
        var handles = SysUser32.EnumTopLevelWindows();
        var result = new List<TopLevelWindow>(Math.Min(handles.Count, 128));
        foreach (var hwnd in handles)
        {
            if (budget.Expired)
            {
                break;
            }

            if (!SysUser32.IsWindowVisible(hwnd))
            {
                continue;
            }

            var exStyle = SysUser32.GetWindowLong(hwnd, SysUser32.GwlExStyle);
            var owner = SysUser32.GetWindow(hwnd, SysUser32.GwOwner);
            var ownerVisible = owner != 0 && SysUser32.IsWindowVisible(owner);
            if (!PassesStyleFilter(exStyle, ownerVisible) || SysDwm.IsCloaked(hwnd))
            {
                continue;
            }

            var title = SysUser32.GetText(hwnd);
            if (string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            var className = SysUser32.GetClass(hwnd);
            if (ShellClasses.Contains(className))
            {
                continue;
            }

            var pid = SysUser32.GetProcessId(hwnd);
            if (pid <= 0)
            {
                continue;
            }

            result.Add(new TopLevelWindow(hwnd, pid, title, className));
        }

        return result;
    }

    /// <summary>
    /// Tool windows never qualify. A window owned by a visible window is a popup/dialog of that window and is
    /// skipped unless it explicitly asks for a taskbar button (WS_EX_APPWINDOW). A window owned by a hidden helper
    /// window is treated as an application window.
    /// </summary>
    internal static bool PassesStyleFilter(int exStyle, bool hasVisibleOwner)
    {
        if ((exStyle & SysUser32.WsExToolWindow) != 0)
        {
            return false;
        }

        return !hasVisibleOwner || (exStyle & SysUser32.WsExAppWindow) != 0;
    }
}

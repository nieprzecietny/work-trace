using WorkTrace.Capture.Windows.SystemNative;
using WorkTrace.Core.Abstractions;

namespace WorkTrace.Capture.Windows.TopLevel;

/// <summary>
/// The foreground window resolved to its root owner, so a focused dialog maps to the application window that
/// <see cref="WindowCollector"/> reports. The owner chain stops at a hidden owner (some frameworks own their main
/// window by an invisible helper window), mirroring the collector's filter. A few user32 calls; safe to call
/// every second from any thread.
/// </summary>
public sealed class ForegroundProbe : IForegroundProbe
{
    private const uint GaRoot = 2;
    private const int MaxOwnerDepth = 16;

    public nint GetForegroundWindow()
    {
        var hwnd = SysUser32.GetForegroundWindow();
        if (hwnd == 0)
        {
            return 0;
        }

        var current = SysUser32.GetAncestor(hwnd, GaRoot);
        if (current == 0)
        {
            current = hwnd;
        }

        for (var depth = 0; depth < MaxOwnerDepth; depth++)
        {
            var owner = SysUser32.GetWindow(current, SysUser32.GwOwner);
            if (owner == 0 || !SysUser32.IsWindowVisible(owner)
                || (SysUser32.GetWindowLong(current, SysUser32.GwlExStyle) & SysUser32.WsExAppWindow) != 0)
            {
                break;
            }

            current = owner;
        }

        return current;
    }
}

using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tray;

/// <summary>Message-only window that owns one global hotkey. Create and use on the tray's STA thread.</summary>
internal sealed class HotkeyWindow : WinForms.NativeWindow, IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0x5754; // "WT"
    private const uint ModNoRepeat = 0x4000;
    private static readonly nint HwndMessage = -3;

    private bool _registered;

    public HotkeyWindow()
    {
        CreateHandle(new WinForms.CreateParams { Parent = HwndMessage });
    }

    public event EventHandler? Pressed;

    /// <summary>Replaces the current registration; false when the combination is taken by another application.</summary>
    public bool Register(Hotkey hotkey)
    {
        Unregister();
        _registered = RegisterHotKey(Handle, HotkeyId, (uint)hotkey.Modifiers | ModNoRepeat, (uint)hotkey.VirtualKey);
        return _registered;
    }

    public void Unregister()
    {
        if (_registered)
        {
            UnregisterHotKey(Handle, HotkeyId);
            _registered = false;
        }
    }

    protected override void WndProc(ref WinForms.Message m)
    {
        if (m.Msg == WmHotkey && m.WParam == HotkeyId)
        {
            Pressed?.Invoke(this, EventArgs.Empty);
            return;
        }

        base.WndProc(ref m);
    }

    public void Dispose()
    {
        Unregister();
        DestroyHandle();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);
}

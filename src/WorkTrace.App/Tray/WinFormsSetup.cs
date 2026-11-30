using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tray;

/// <summary>
/// The process-wide WinForms settings, applied once before the first window. The tray is no longer the only place
/// that opens one (the port question comes before it), and setting the text rendering default after a window
/// exists throws.
/// </summary>
internal static class WinFormsSetup
{
    private static readonly Lock Sync = new();
    private static bool _done;

    public static void EnsureInitialized()
    {
        lock (Sync)
        {
            if (_done)
            {
                return;
            }

            _done = true;
            WinForms.Application.SetHighDpiMode(WinForms.HighDpiMode.PerMonitorV2);
            WinForms.Application.EnableVisualStyles();
            try
            {
                WinForms.Application.SetCompatibleTextRenderingDefault(false);
            }
            catch (InvalidOperationException)
            {
                // A window exists already (a host that opened one first, a test run): the default stays as it is.
                // Not worth failing the start for; the popups draw their text themselves.
            }
        }
    }
}

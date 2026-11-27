using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tray;

/// <summary>
/// Runs the notification-area icon on its own STA thread with a WinForms message loop,
/// next to the ASP.NET Core host in the same process. Baseline; the app-shell work package extends it.
/// </summary>
public sealed class TrayHost(IHostApplicationLifetime lifetime) : IHostedService
{
    private Thread? _thread;
    private WinForms.Control? _invoker;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => RunMessageLoop(ready))
        {
            IsBackground = true,
            Name = "worktrace-tray",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        return ready.Task;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        var invoker = _invoker;
        if (invoker is { IsHandleCreated: true, IsDisposed: false })
        {
            invoker.BeginInvoke(WinForms.Application.ExitThread);
        }

        return Task.CompletedTask;
    }

    private void RunMessageLoop(TaskCompletionSource ready)
    {
        try
        {
            WinForms.Application.SetHighDpiMode(WinForms.HighDpiMode.PerMonitorV2);

            using var invoker = new WinForms.Control();
            invoker.CreateControl();
            _ = invoker.Handle;
            _invoker = invoker;

            using var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("Zakończ", null, (_, _) => lifetime.StopApplication());

            using var icon = new WinForms.NotifyIcon
            {
                Icon = System.Drawing.SystemIcons.Application,
                Text = "WorkTrace",
                ContextMenuStrip = menu,
                Visible = true,
            };

            ready.TrySetResult();
            WinForms.Application.Run();
            icon.Visible = false;
        }
        catch (Exception ex)
        {
            ready.TrySetException(ex);
        }
    }
}

using WorkTrace.App.Hosting;
using WorkTrace.App.Tray;
using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tests.Tray;

/// <summary>
/// The port question as the start shows it: on a thread of its own, with its own message loop, before the tray
/// exists. The card appears in the corner of the desktop for a moment, for an invented program, and takes no
/// focus; nothing is closed. Category=Live, so the default test run skips it.
/// </summary>
[Trait("Category", "Live")]
public sealed class PortConflictLiveTests
{
    private static readonly PortConflict Conflict = new(41000, PortBlock.Program, new PortHolder(4321, "acme-sync", CanClose: true));

    [Fact]
    public async Task The_card_is_shown_and_a_click_on_it_is_the_answer()
    {
        var shownOnSta = false;

        var answer = await PortConflictForm.AskAsync(Conflict, CancellationToken.None, form =>
        {
            shownOnSta = form.Visible && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA;

            // A click after the grace period, on the card's own thread, as the pointer would deliver it.
            var timer = new WinForms.Timer { Interval = (int)PortConflictForm.ClickGrace.TotalMilliseconds + 200 };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                timer.Dispose();
                form.CloseRow.PerformClick();
            };
            timer.Start();
        }).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(shownOnSta);
        Assert.Equal(PortChoice.CloseProgram, answer);
    }

    [Fact]
    public async Task A_cancelled_start_takes_the_card_down_with_another_port_as_the_answer()
    {
        using var cancel = new CancellationTokenSource();
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var asking = PortConflictForm.AskAsync(Conflict, cancel.Token, _ => shown.TrySetResult());
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await cancel.CancelAsync();

        Assert.Equal(PortChoice.UseAnotherPort, await asking.WaitAsync(TimeSpan.FromSeconds(20)));
    }
}

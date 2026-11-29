using Microsoft.Extensions.DependencyInjection;
using WorkTrace.App.Services;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests.Runtime;

/// <summary>
/// While the machine sleeps the process does not tick. That time must be recorded as Suspended, so it shows up as a
/// gap the user can assign (an afternoon at the workbench with the laptop asleep), not as a hole reports ignore.
/// </summary>
public class SleepTests
{
    private static FakeCollector Windows() =>
        new("windows", () => [RuntimeHarness.Window(0x10, "kicad", "sterownik-plc.kicad_pro - KiCad")]);

    [Fact]
    public async Task A_sleep_between_two_ticks_is_recorded_as_suspended_and_reported_as_a_gap()
    {
        using var harness = new RuntimeHarness(Windows());
        harness.Probe.Foreground = 0x10;
        await harness.StepsAsync(5);
        var asleepFrom = harness.Clock.UtcNow;

        await harness.StepAsync(TimeSpan.FromMinutes(45));
        var awakeAt = harness.Clock.UtcNow;
        await harness.StepsAsync(5);

        var states = await harness.App.Tracking.GetSessionStatesAsync(RuntimeHarness.T0.AddDays(-1), RuntimeHarness.T0.AddDays(1));
        var suspended = Assert.Single(states, row => row.State == SessionState.Suspended);
        Assert.Equal(asleepFrom, suspended.StartUtc);
        Assert.Equal(awakeAt, suspended.EndUtc);

        // No span runs across the sleep.
        var spans = await harness.AllSpansAsync();
        Assert.DoesNotContain(spans, span => span.StartUtc < awakeAt && span.EndUtc > asleepFrom);
        Assert.Contains(spans, span => span.StartUtc == awakeAt);

        var reports = harness.App.Reports;
        var result = await reports.AllocateAsync(RuntimeHarness.T0.AddHours(-1), RuntimeHarness.T0.AddHours(3));
        var gap = Assert.Single(result.Gaps);
        Assert.Equal(GapReason.Suspended, gap.Reason);
        Assert.Equal(asleepFrom, gap.StartUtc);
        Assert.Equal(awakeAt, gap.EndUtc);
    }

    [Fact]
    public async Task A_sleep_while_tracking_is_paused_stays_a_hole()
    {
        using var harness = new RuntimeHarness(Windows());
        harness.Probe.Foreground = 0x10;
        await harness.StepsAsync(3);
        await harness.App.Services.GetRequiredService<IAppControl>().PauseAsync(null);
        await harness.StepsAsync(2);

        await harness.StepAsync(TimeSpan.FromMinutes(45));
        await harness.StepsAsync(2);

        var states = await harness.App.Tracking.GetSessionStatesAsync(RuntimeHarness.T0.AddDays(-1), RuntimeHarness.T0.AddDays(1));
        Assert.DoesNotContain(states, row => row.State == SessionState.Suspended);

        var reports = harness.App.Reports;
        var result = await reports.AllocateAsync(RuntimeHarness.T0.AddHours(-1), RuntimeHarness.T0.AddHours(3));
        Assert.Empty(result.Gaps);
    }
}

using System.Diagnostics;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests.Runtime;

public sealed class CaptureEngineTests
{
    private static readonly RawSignal Notes = RuntimeHarness.Window(1, "notepad", "acme-plan.txt - Notatnik");
    private static readonly RawSignal Sheet = RuntimeHarness.Window(2, "kicad", "globex-board.kicad_pro - KiCad");

    [Fact]
    public async Task Spans_tile_across_ticks()
    {
        using var h = new RuntimeHarness(new FakeCollector("windows", () => [Notes, Sheet]));
        h.Probe.Foreground = 1;
        await h.StepsAsync(3);
        var switchAt = h.Clock.UtcNow + TimeSpan.FromSeconds(2);
        h.Probe.Foreground = 2;
        await h.StepsAsync(3);
        var stopAt = h.Clock.UtcNow;
        await h.Engine.StopAsync();

        var signals = (await h.App.Tracking.GetAllSignalsAsync()).ToDictionary(s => s.Identity.Process, s => s.Id);
        var spans = await h.AllSpansAsync();
        var notesFocus = spans.Single(s => s.SignalId == signals["notepad"] && s.Kind == SpanKind.Focused);
        var sheetFocus = spans.Single(s => s.SignalId == signals["kicad"] && s.Kind == SpanKind.Focused);
        Assert.Equal(RuntimeHarness.T0.AddSeconds(2), notesFocus.StartUtc);
        Assert.Equal(switchAt, notesFocus.EndUtc);
        Assert.Equal(notesFocus.EndUtc, sheetFocus.StartUtc);
        Assert.Equal(stopAt, sheetFocus.EndUtc);
        Assert.All(spans.Where(s => s.Kind == SpanKind.Present), s =>
        {
            Assert.Equal(RuntimeHarness.T0.AddSeconds(2), s.StartUtc);
            Assert.Equal(stopAt, s.EndUtc);
        });

        var states = await h.App.Tracking.GetSessionStatesAsync(RuntimeHarness.T0, stopAt.AddMinutes(1));
        Assert.Equal(SessionState.Active, states.Single().State);
    }

    [Fact]
    public async Task Failing_and_timing_out_collectors_do_not_disturb_the_others()
    {
        var blocking = new FakeCollector("office", (_, _) =>
        {
            // Ignores cancellation and blocks its thread.
            Thread.Sleep(3000);
            return Task.FromResult<IReadOnlyList<RawSignal>>([]);
        }, timeout: TimeSpan.FromMilliseconds(200));
        var hanging = new FakeCollector("explorer", async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return [];
        }, timeout: TimeSpan.FromMilliseconds(200));
        var failing = new FakeCollector("browser", () => throw new InvalidOperationException("WTFIXTURE secret window text"));
        var good = new FakeCollector("windows", () => [Notes]);
        using var h = new RuntimeHarness(blocking, hanging, failing, good);
        h.Probe.Foreground = 1;

        var watch = Stopwatch.StartNew();
        await h.StepsAsync(4);
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(6), $"took {watch.Elapsed}");
        var spans = await h.AllSpansAsync();
        Assert.Equal(2, spans.Count); // one focused and one present span of the good collector's signal, not fragmented
        var health = h.Engine.Health().ToDictionary(x => x.Name);
        Assert.Equal("InvalidOperationException", health["browser"].LastFailure);
        Assert.Equal("TimeoutException", health["explorer"].LastFailure);
        Assert.Equal("TimeoutException", health["office"].LastFailure);
        Assert.Null(health["windows"].LastFailure);
        Assert.Equal(1, health["windows"].LastSignalCount);
        Assert.DoesNotContain(health.Values, x => x.LastFailure?.Contains("WTFIXTURE", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task Last_good_result_is_reused_until_stale()
    {
        var calls = 0;
        var flaky = new FakeCollector("windows", () => ++calls == 1 ? [Notes] : throw new TimeoutException(), interval: TimeSpan.FromSeconds(2));
        using var h = new RuntimeHarness(flaky);
        h.Probe.Foreground = 1;

        await h.StepsAsync(3); // 4 s after the good run: still fresh (3 intervals + timeout = 7 s)
        var spans = await h.AllSpansAsync();
        Assert.Equal(2, spans.Count);

        await h.StepsAsync(3); // 10 s: stale, the signal disappears
        Assert.Empty(h.Engine.Runners.Single().Current(h.Clock.UtcNow));
        spans = await h.AllSpansAsync();
        Assert.All(spans, s => Assert.True(s.EndUtc < h.Clock.UtcNow));
    }

    [Fact]
    public async Task Disabled_collectors_are_not_run()
    {
        var office = new FakeCollector("office", () => [Sheet]);
        using var h = new RuntimeHarness(office, new FakeCollector("windows", () => [Notes]));
        await h.App.Settings.SaveAsync(new TrackerSettings { DisabledCollectors = ["Office"] });
        h.Probe.Foreground = 1;

        await h.StepsAsync(2);

        Assert.Equal(0, office.Calls);
        Assert.DoesNotContain(await h.App.Tracking.GetAllSignalsAsync(), s => s.Identity.Process == "kicad");
    }

    [Fact]
    public async Task Pause_records_paused_and_stops_spans()
    {
        using var h = new RuntimeHarness(new FakeCollector("windows", () => [Notes]));
        h.Probe.Foreground = 1;
        await h.StepsAsync(2);
        await h.App.Control.PauseAsync(null);
        var pausedAt = h.Clock.UtcNow + TimeSpan.FromSeconds(2);
        await h.StepsAsync(3);

        var spans = await h.AllSpansAsync();
        Assert.Equal(2, spans.Count);
        Assert.All(spans, s => Assert.Equal(pausedAt, s.EndUtc));
        var states = await h.App.Tracking.GetSessionStatesAsync(RuntimeHarness.T0, h.Clock.UtcNow.AddMinutes(1));
        Assert.Equal([SessionState.Active, SessionState.Paused], states.Select(s => s.State));
        Assert.Equal(pausedAt, states[1].StartUtc);

        await h.App.Control.ResumeAsync();
        var resumedAt = h.Clock.UtcNow + TimeSpan.FromSeconds(2);
        await h.StepAsync();
        spans = await h.AllSpansAsync();
        Assert.Equal(4, spans.Count);
        Assert.Equal(2, spans.Count(s => s.StartUtc == resumedAt));
    }

    [Fact]
    public async Task Private_mode_stores_placeholders_only()
    {
        using var h = new RuntimeHarness(new FakeCollector("windows", () => [Notes, Sheet]));
        await h.App.Control.SetPrivateModeAsync(true);
        h.Probe.Foreground = 1;

        await h.StepsAsync(3);
        await h.Engine.StopAsync();

        var signals = await h.App.Tracking.GetAllSignalsAsync();
        var placeholder = Assert.Single(signals);
        Assert.Equal(SignalKey.PrivatePlaceholder(SignalSource.Window), placeholder.Identity);
        Assert.Equal(PrivacyClass.Private, placeholder.Privacy);
        Assert.Empty(placeholder.Attributes);
        Assert.False(h.DatabaseFilesContain("acme-plan"));
        Assert.NotEmpty(await h.AllSpansAsync());
    }

    [Fact]
    public async Task Focus_change_runs_the_window_collector_early()
    {
        var windows = new FakeCollector("windows", () => [Notes, Sheet], interval: TimeSpan.FromSeconds(3));
        using var h = new RuntimeHarness(windows);
        h.Probe.Foreground = 1;
        await h.StepAsync();
        var before = windows.Calls;

        h.Clock.Advance(TimeSpan.FromSeconds(1));
        h.Probe.Foreground = 2;
        await h.Engine.TickAsync(); // no RunCollectorsAsync: only the focus change triggers the run

        Assert.Equal(before + 1, windows.Calls);
    }

    [Fact]
    public async Task New_signals_raise_signals_stored_once()
    {
        using var h = new RuntimeHarness(new FakeCollector("windows", () => [Notes]));
        var raised = 0;
        h.Engine.SignalsStored += (_, _) => raised++;
        h.Probe.Foreground = 1;

        await h.StepsAsync(3);

        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task Ticks_report_state_for_the_tray()
    {
        using var h = new RuntimeHarness(new FakeCollector("windows", () => [Notes]));
        var ticks = new List<WorkTrace.App.Runtime.CaptureTick>();
        h.Engine.Ticked += (_, t) => ticks.Add(t);
        await h.StepAsync();
        h.Monitor.State = SessionState.Locked;
        await h.StepAsync();

        Assert.Equal([SessionState.Active, SessionState.Locked], ticks.Select(t => t.State));
        Assert.Null(ticks[0].PreviousAtUtc);
        Assert.Equal(ticks[0].AtUtc, ticks[1].PreviousAtUtc);
    }
}

using System.Globalization;
using WorkTrace.App.Workbench;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using static WorkTrace.App.Tests.Workbench.WorkbenchHost;

namespace WorkTrace.App.Tests.Workbench;

public sealed class TodayServiceTests
{
    /// <summary>
    /// acme CAD focused 09:00–10:00 with a globex SSH session present in the background (touched 08:50–09:00),
    /// a private tab 10:00–10:10, idle 10:10–10:40, a manual initech entry 11:00–11:30.
    /// </summary>
    private static async Task<(WorkbenchHost Host, Topic Acme, Topic Globex, Topic Initech)> SetupAsync()
    {
        var host = await CreateAsync();
        var acme = await host.TopicAsync("acme");
        var project = await host.TopicAsync("Modernizacja sieci", acme.Id);
        var globex = await host.TopicAsync("globex");
        var initech = await host.TopicAsync("initech");
        var cad = Window("acmecad", "Projekt acme");
        var ssh = Ssh("db.globex.test");
        var priv = NormalizedSignal.PrivatePlaceholder(SignalSource.BrowserTab, 0, true);

        await host.SnapAsync(At(8, 50), SessionState.Active, ssh);
        await host.SnapAsync(At(9, 0), SessionState.Active, cad, ssh);
        await host.SnapAsync(At(10, 0), SessionState.Active, priv, ssh);
        await host.SnapAsync(At(10, 10), SessionState.Idle, null, ssh);
        await host.SnapAsync(At(10, 40), SessionState.Active, cad);
        await host.SnapAsync(At(11, 0), SessionState.Active, cad);
        await host.StopAsync(At(11, 0));
        await host.Manual.CreateAsync(new ManualEntry { TopicId = initech.Id, StartUtc = At(11, 0), EndUtc = At(11, 30), Origin = ManualEntryOrigin.Retro });

        await host.Triage.AssignAsync((await host.SignalAsync(cad)).Id, project.Id, null);
        await host.Triage.AssignAsync((await host.SignalAsync(ssh)).Id, globex.Id, null);
        return (host, project, globex, initech);
    }

    [Theory]
    [InlineData(AllocationMode.Weighted)]
    [InlineData(AllocationMode.Equal)]
    [InlineData(AllocationMode.Full)]
    [InlineData(AllocationMode.ForegroundOnly)]
    public async Task Totals_equal_the_engine_and_the_summarizer_for_the_same_day(AllocationMode mode)
    {
        var (host, _, _, _) = await SetupAsync();
        await using var _host = host;

        var view = await host.Today.GetAsync(Day, mode);

        var (from, to) = host.Reports.RangeOf(Day, Day);
        var result = host.Get<IAllocationEngine>().Allocate(await host.Reports.LoadInputAsync(from, to));
        var expected = host.Get<IAllocationSummarizer>().Summarize(result, mode, Zone, RoundingRule.None).Where(t => t.Day == Day).ToList();

        foreach (var total in expected.Where(t => t.Bucket == AllocationBucket.Topic))
        {
            var row = view.Topics.Single(r => r.TopicId == total.TopicId);
            Assert.Equal(total.Duration, row.Duration);
            Assert.Equal(total.ForegroundDuration, row.Foreground);
            Assert.Equal(total.ManualDuration, row.Manual);
        }

        foreach (var row in view.Others)
        {
            var sum = expected.Where(t => t.Bucket == row.Bucket).Aggregate(TimeSpan.Zero, (a, t) => a + t.Duration);
            Assert.Equal(sum, row.Duration);
        }

        Assert.Equal(expected.Aggregate(TimeSpan.Zero, (a, t) => a + t.Duration), view.Sum.Duration);
        Assert.Equal(3, view.Others.Count);
        Assert.Equal(["Nieprzypisane", "Prywatne", "Ignorowane"], view.Others.Select(o => o.Path).ToArray());
    }

    [Fact]
    public async Task Weighted_day_shows_full_paths_foreground_and_manual_time()
    {
        var (host, project, globex, initech) = await SetupAsync();
        await using var _host = host;

        var view = await host.Today.GetAsync(Day, AllocationMode.Weighted);

        var acmeRow = view.Topics.Single(r => r.TopicId == project.Id);
        Assert.Equal("acme / Modernizacja sieci", acmeRow.Path);
        Assert.Equal(TimeSpan.FromMinutes(80), acmeRow.Foreground);
        Assert.Equal(TimeSpan.FromMinutes(30), view.Topics.Single(r => r.TopicId == initech.Id).Manual);
        Assert.Contains(view.Topics, r => r.TopicId == globex.Id && r.Duration > TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromMinutes(10), view.Others.Single(o => o.Bucket == AllocationBucket.Private).Foreground);
    }

    [Fact]
    public async Task Timeline_has_a_lane_per_thread_with_distinct_slice_kinds_states_and_gaps()
    {
        var (host, project, globex, initech) = await SetupAsync();
        await using var _host = host;

        var timeline = (await host.Today.GetAsync(Day, AllocationMode.Weighted)).Timeline;

        Assert.Equal(At(8, 0), timeline.StartUtc);
        Assert.Equal(At(12, 0), timeline.EndUtc);
        var acmeLane = timeline.Lanes.Single(l => l.TopicId == project.Id);
        Assert.All(acmeLane.Segments, s => Assert.Equal(SliceKind.Foreground, s.Kind));
        Assert.Contains(timeline.Lanes.Single(l => l.TopicId == globex.Id).Segments, s => s.Kind == SliceKind.Background);
        var manual = Assert.Single(timeline.Lanes.Single(l => l.TopicId == initech.Id).Segments);
        Assert.Equal(SliceKind.Manual, manual.Kind);
        Assert.Equal(75, manual.LeftPct, 3);
        Assert.Equal(12.5, manual.WidthPct, 3);
        Assert.Contains("udział 100%", manual.Tooltip);
        Assert.Contains(timeline.States, b => b.Kind == "idle");
        var gap = Assert.Single(timeline.Gaps);
        Assert.Equal(At(10, 10), gap.StartUtc);
        Assert.Contains(timeline.Ticks, t => t.Label == "10:00");
    }

    [Fact]
    public async Task Threads_beyond_the_top_lanes_fold_into_the_rest_lane()
    {
        await using var host = await CreateAsync();
        var start = At(8, 0);
        for (var i = 0; i < TodayService.MaxLanes + 2; i++)
        {
            var topic = await host.TopicAsync($"acme {i:00}");
            var w = Window("acmecad", $"Rysunek {i:00}");
            await host.FocusAsync(w, start.AddMinutes(i * 10), start.AddMinutes(i * 10 + 10 - i));
            await host.Triage.AssignAsync((await host.SignalAsync(w)).Id, topic.Id, null);
        }

        var lanes = (await host.Today.GetAsync(Day, AllocationMode.Weighted)).Timeline.Lanes;

        Assert.Equal(TodayService.MaxLanes, lanes.Count);
        var rest = lanes[^1];
        Assert.True(rest.IsRest);
        Assert.Equal("pozostałe (3)", rest.Label);
        Assert.Equal(3, rest.Segments.Count);
        Assert.Equal("acme 00", lanes[0].Label);
    }

    [Fact]
    public async Task Day_signals_list_focused_time_and_offer_assignment_only_for_unassigned_business()
    {
        var (host, project, _, _) = await SetupAsync();
        await using var _host = host;
        var loose = Window("acmecad", "Luźny szkic");
        await host.FocusAsync(loose, At(12, 0), At(12, 5));
        await host.Refresher.RefreshAsync();

        var signals = (await host.Today.GetAsync(Day, AllocationMode.Weighted)).Signals;

        Assert.Equal("Projekt acme", signals[0].Name);
        Assert.Equal(TimeSpan.FromMinutes(80), signals[0].Focused);
        Assert.Equal("acme / Modernizacja sieci", signals[0].Topic);
        Assert.False(signals[0].CanAssign);
        var priv = signals.Single(s => s.Name == "(prywatne)");
        Assert.False(priv.CanAssign);
        var row = signals.Single(s => s.Name == "Luźny szkic");
        Assert.True(row.CanAssign);

        await host.Today.AssignAsync(row.SignalId, project.Id, "szkic");

        Assert.Equal("acme / Modernizacja sieci", (await host.Today.GetAsync(Day, AllocationMode.Weighted)).Signals.Single(s => s.SignalId == row.SignalId).Topic);
    }

    [Fact]
    public async Task Now_strip_shows_state_foreground_background_pins_and_timer_for_today()
    {
        await using var host = await CreateAsync(At(9, 30));
        var acme = await host.TopicAsync("acme");
        var globex = await host.TopicAsync("globex");
        var cad = Window("acmecad", "Projekt acme");
        var ssh = Ssh("db.globex.test");
        await host.SnapAsync(At(9, 0), SessionState.Active, ssh);
        await host.SnapAsync(At(9, 5), SessionState.Active, cad, ssh);
        await host.SnapAsync(At(9, 30), SessionState.Active, cad, ssh);
        await host.Triage.AssignAsync((await host.SignalAsync(cad)).Id, acme.Id, null);
        await host.Triage.AssignAsync((await host.SignalAsync(ssh)).Id, globex.Id, null);
        host.Clock.UtcNow = At(9, 10);
        await host.Control.PinAsync(globex.Id);
        host.Clock.UtcNow = At(9, 30);

        var view = await host.Today.GetAsync(Day, AllocationMode.Weighted);

        Assert.True(view.IsToday);
        var now = view.Now!;
        Assert.Equal(SessionState.Active, now.State);
        Assert.Equal(["acme"], now.Foreground.ToArray());
        Assert.Contains("globex", now.Background);
        Assert.Equal(["globex"], now.Pins.ToArray());
        Assert.Null(now.Timer);

        Assert.Null((await host.Today.GetAsync(Day.AddDays(-1), AllocationMode.Weighted)).Now);
    }

    [Fact]
    public async Task Empty_day_draws_eight_to_four()
    {
        await using var host = await CreateAsync();

        var view = await host.Today.GetAsync(Day.AddDays(-3), AllocationMode.Weighted);

        Assert.Empty(view.Timeline.Lanes);
        Assert.Equal(Local(Day.AddDays(-3), 8, 0), view.Timeline.StartUtc);
        Assert.Equal(Local(Day.AddDays(-3), 16, 0), view.Timeline.EndUtc);
        Assert.Equal(TimeSpan.Zero, view.Sum.Duration);
        Assert.Empty(view.Signals);
    }

    [Fact]
    public void Css_numbers_are_invariant_under_the_polish_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        var previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pl-PL");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("pl-PL");
            Assert.Equal("12,5", 12.5.ToString(CultureInfo.CurrentCulture));
            Assert.Equal("12.5%", Css.Pct(12.5));
            Assert.Equal("0.333", Css.Num(1.0 / 3));
            Assert.Equal("100", Css.Num(100));
            Assert.Equal("0", Css.Num(double.NaN));
            Assert.Equal("1234.5", Css.Num(1234.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }
}

using WorkTrace.App.Runtime;
using WorkTrace.App.Services;
using WorkTrace.App.Tray;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests.Runtime;

public sealed class TrayPromptTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 23, 9, 0, 0, TimeSpan.Zero);
    private static readonly TrackerSettings Settings = new() { MinGapMinutes = 5, ManualTimerReminderMinutes = 10, MaxSnapshotGapSeconds = 30 };
    private static readonly AppStatus Idle = AppStatus.Initial(false);

    private sealed class Ticks(PromptPlanner planner)
    {
        private DateTimeOffset? _previous;

        public DateTimeOffset At { get; private set; } = T0;

        public List<PromptDecision> Decisions { get; } = [];

        /// <summary>Ticks every 2 s in <paramref name="state"/> for <paramref name="length"/>.</summary>
        public void Run(SessionState state, TimeSpan length, AppStatus? status = null)
        {
            var end = At + length;
            while (At < end)
            {
                Decisions.Add(planner.Observe(new CaptureTick(At, state, _previous, false, Settings), status ?? Idle));
                _previous = At;
                At += TimeSpan.FromSeconds(2);
            }
        }

        public void Jump(TimeSpan by) => At += by;
    }

    [Fact]
    public void A_night_away_is_not_prompted()
    {
        var ticks = new Ticks(new PromptPlanner());
        ticks.Run(SessionState.Active, TimeSpan.FromMinutes(1));
        ticks.Jump(PromptPlanner.MaxPromptedAway + TimeSpan.FromMinutes(30));
        ticks.Run(SessionState.Active, TimeSpan.FromSeconds(10));

        Assert.DoesNotContain(ticks.Decisions, decision => decision.Gap is not null);
    }

    [Fact]
    public void Gap_is_offered_on_return_after_a_long_enough_absence()
    {
        var ticks = new Ticks(new PromptPlanner());
        ticks.Run(SessionState.Active, TimeSpan.FromMinutes(1));
        var awayFrom = ticks.At;
        ticks.Run(SessionState.Locked, TimeSpan.FromMinutes(20));
        var back = ticks.At;
        ticks.Run(SessionState.Active, TimeSpan.FromMinutes(1));

        var gap = Assert.Single(ticks.Decisions, d => d.Gap is not null).Gap!;
        Assert.Equal(awayFrom, gap.StartUtc);
        Assert.Equal(back, gap.EndUtc);
        Assert.Equal("Nie było Cię 20 min — co robiłeś?", GapPrompts.Question(gap));
    }

    [Fact]
    public void Short_absences_and_paused_time_are_not_gaps()
    {
        var ticks = new Ticks(new PromptPlanner());
        ticks.Run(SessionState.Active, TimeSpan.FromMinutes(1));
        ticks.Run(SessionState.Idle, TimeSpan.FromMinutes(3));
        ticks.Run(SessionState.Active, TimeSpan.FromMinutes(1));
        ticks.Run(SessionState.Idle, TimeSpan.FromMinutes(10));
        ticks.Run(SessionState.Paused, TimeSpan.FromMinutes(10));
        ticks.Run(SessionState.Active, TimeSpan.FromMinutes(1));

        Assert.All(ticks.Decisions, d => Assert.Null(d.Gap));
    }

    [Fact]
    public void A_sleep_between_ticks_is_a_gap()
    {
        var ticks = new Ticks(new PromptPlanner());
        ticks.Run(SessionState.Active, TimeSpan.FromMinutes(1));
        var last = ticks.At - TimeSpan.FromSeconds(2);
        ticks.Jump(TimeSpan.FromMinutes(75));
        ticks.Run(SessionState.Active, TimeSpan.FromMinutes(1));

        var gap = Assert.Single(ticks.Decisions, d => d.Gap is not null).Gap!;
        Assert.Equal(last, gap.StartUtc);
        Assert.Equal("Nie było Cię 1 h 15 min — co robiłeś?", GapPrompts.Question(gap));
    }

    [Fact]
    public void Forgotten_timer_reminds_once_per_period_of_continuous_activity()
    {
        var timer = new ManualEntry { Id = 5, TopicId = 1, StartUtc = T0 };
        var running = Idle with { RunningTimer = timer, RunningTopic = new Topic { Id = 1, Name = "acme" } };
        var ticks = new Ticks(new PromptPlanner());

        ticks.Run(SessionState.Active, TimeSpan.FromMinutes(9), running);
        Assert.All(ticks.Decisions, d => Assert.Null(d.RemindTimer));

        ticks.Run(SessionState.Active, TimeSpan.FromMinutes(10), running);
        Assert.Single(ticks.Decisions, d => d.RemindTimer is not null);

        // Idle interrupts the continuous activity; the clock starts again on return.
        ticks.Run(SessionState.Idle, TimeSpan.FromMinutes(1), running);
        ticks.Run(SessionState.Active, TimeSpan.FromMinutes(9), running);
        Assert.Single(ticks.Decisions, d => d.RemindTimer is not null);
        ticks.Run(SessionState.Active, TimeSpan.FromMinutes(2), running);
        Assert.Equal(2, ticks.Decisions.Count(d => d.RemindTimer is not null));

        // No timer, no reminder.
        ticks.Run(SessionState.Active, TimeSpan.FromMinutes(30));
        Assert.Equal(2, ticks.Decisions.Count(d => d.RemindTimer is not null));
    }

    [Fact]
    public async Task Resolving_a_gap_creates_a_gap_entry_and_notifies_data()
    {
        using var app = new TestApp(T0.AddHours(2));
        var topic = await app.TopicAsync("acme");
        var changes = new List<AppChange>();
        app.Control.Changed += (_, e) => changes.Add(e.Change);
        var gap = new GapCandidate(T0, T0.AddMinutes(75));
        Assert.True(await GapPrompts.IsUncoveredAsync(app.Manual, gap));

        var entry = await GapPrompts.ResolveAsync(app.Manual, app.Control, gap, topic.Id);
        var pause = await GapPrompts.ResolveAsync(app.Manual, app.Control, new GapCandidate(T0.AddHours(1.5), T0.AddHours(1.75)), null);

        Assert.Equal(ManualEntryOrigin.Gap, entry.Origin);
        Assert.Equal((T0, T0.AddMinutes(75)), (entry.StartUtc, entry.EndUtc!.Value));
        Assert.Null(pause.TopicId);
        Assert.Equal([AppChange.Data, AppChange.Data], changes);
        Assert.False(await GapPrompts.IsUncoveredAsync(app.Manual, gap));
    }
}

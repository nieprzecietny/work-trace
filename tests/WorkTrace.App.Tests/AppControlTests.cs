using WorkTrace.App.Services;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests;

public sealed class AppControlTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 23, 9, 0, 0, TimeSpan.Zero);
    private readonly TestApp _app = new(T0);

    private List<AppChange> CaptureChanges()
    {
        var changes = new List<AppChange>();
        _app.Control.Changed += (_, e) => changes.Add(e.Change);
        return changes;
    }

    [Fact]
    public async Task Start_and_stop_the_manual_timer()
    {
        var topic = await _app.TopicAsync("globex");
        var changes = CaptureChanges();

        var started = await _app.Control.StartTimerAsync(topic.Id, " lutowanie ", "");
        _app.Clock.Advance(TimeSpan.FromMinutes(42));
        var stopped = await _app.Control.StopTimerAsync();

        Assert.True(started.IsRunning);
        Assert.Equal(ManualEntryOrigin.Timer, started.Origin);
        Assert.Equal("lutowanie", started.Activity);
        Assert.Null(started.Note);
        Assert.NotNull(stopped);
        Assert.Equal(T0 + TimeSpan.FromMinutes(42), stopped.EndUtc);
        Assert.Null(await _app.Manual.GetRunningAsync());
        Assert.Null(_app.Control.Status.RunningTimer);
        Assert.Equal([AppChange.ManualTimer, AppChange.ManualTimer], changes);
    }

    [Fact]
    public async Task Status_shows_the_running_timer_and_its_topic()
    {
        var topic = await _app.TopicAsync("globex");

        await _app.Control.StartTimerAsync(topic.Id, null, null);

        Assert.NotNull(_app.Control.Status.RunningTimer);
        Assert.Equal("globex", _app.Control.Status.RunningTopic?.Name);
    }

    [Fact]
    public async Task Starting_a_timer_stops_the_running_one()
    {
        var a = await _app.TopicAsync("acme");
        var b = await _app.TopicAsync("globex");

        var first = await _app.Control.StartTimerAsync(a.Id, null, null);
        _app.Clock.Advance(TimeSpan.FromMinutes(10));
        var second = await _app.Control.StartTimerAsync(b.Id, null, null);

        var entries = await _app.Manual.GetAsync(T0 - TimeSpan.FromHours(1), T0 + TimeSpan.FromHours(1));
        Assert.Equal(2, entries.Count);
        Assert.Equal(T0 + TimeSpan.FromMinutes(10), entries.Single(e => e.Id == first.Id).EndUtc);
        Assert.Equal(second.Id, (await _app.Manual.GetRunningAsync())?.Id);
    }

    [Fact]
    public async Task Stop_without_a_running_timer_returns_null()
    {
        Assert.Null(await _app.Control.StopTimerAsync());
    }

    [Fact]
    public async Task Timer_for_an_unknown_topic_is_rejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _app.Control.StartTimerAsync(12345, null, null));
        Assert.Null(await _app.Manual.GetRunningAsync());
    }

    [Fact]
    public async Task Stopping_a_forgotten_timer_caps_it_at_the_maximum()
    {
        var topic = await _app.TopicAsync("globex");
        await _app.Control.StartTimerAsync(topic.Id, null, null);
        _app.Clock.Advance(TimeSpan.FromHours(9));

        var stopped = await _app.Control.StopTimerAsync();

        Assert.Equal(T0 + TimeSpan.FromHours(new TrackerSettings().ManualTimerMaxHours), stopped?.EndUtc);
    }

    [Fact]
    public async Task Tick_hard_stops_a_timer_past_the_maximum()
    {
        await _app.Settings.SaveAsync(new TrackerSettings { ManualTimerMaxHours = 2 });
        var topic = await _app.TopicAsync("globex");
        await _app.Control.StartTimerAsync(topic.Id, null, null);

        _app.Clock.Advance(TimeSpan.FromMinutes(119));
        await _app.Control.TickAsync();
        Assert.NotNull(await _app.Manual.GetRunningAsync());

        _app.Clock.Advance(TimeSpan.FromMinutes(5));
        await _app.Control.TickAsync();
        Assert.Null(await _app.Manual.GetRunningAsync());
        var entry = (await _app.Manual.GetAsync(T0, T0 + TimeSpan.FromHours(3))).Single();
        Assert.Equal(T0 + TimeSpan.FromHours(2), entry.EndUtc);
    }

    [Fact]
    public async Task Timed_pause_expires_by_itself()
    {
        var changes = CaptureChanges();

        await _app.Control.PauseAsync(TimeSpan.FromMinutes(15));

        Assert.True(_app.Control.Status.IsPaused);
        Assert.Equal(T0 + TimeSpan.FromMinutes(15), _app.Control.Status.PausedUntilUtc);
        Assert.True(_app.Control.IsPausedAt(T0 + TimeSpan.FromMinutes(14)));
        Assert.False(_app.Control.IsPausedAt(T0 + TimeSpan.FromMinutes(15)));

        _app.Clock.Advance(TimeSpan.FromMinutes(10));
        await _app.Control.TickAsync();
        Assert.True(_app.Control.Status.IsPaused);

        _app.Clock.Advance(TimeSpan.FromMinutes(6));
        await _app.Control.TickAsync();
        Assert.False(_app.Control.Status.IsPaused);
        Assert.Null(_app.Control.Status.PausedUntilUtc);
        Assert.Equal([AppChange.Pause, AppChange.Pause], changes);
    }

    [Fact]
    public async Task Indefinite_pause_lasts_until_resumed()
    {
        await _app.Control.PauseAsync(null);
        _app.Clock.Advance(TimeSpan.FromDays(2));
        await _app.Control.TickAsync();

        Assert.True(_app.Control.Status.IsPaused);
        Assert.Null(_app.Control.Status.PausedUntilUtc);
        Assert.True(_app.Control.IsPausedAt(_app.Clock.UtcNow));

        await _app.Control.ResumeAsync();
        Assert.False(_app.Control.Status.IsPaused);
        Assert.False(_app.Control.IsPausedAt(_app.Clock.UtcNow));
    }

    [Fact]
    public async Task Pausing_again_replaces_the_previous_pause()
    {
        await _app.Control.PauseAsync(null);
        await _app.Control.PauseAsync(TimeSpan.FromHours(1));

        Assert.Equal(T0 + TimeSpan.FromHours(1), _app.Control.Status.PausedUntilUtc);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _app.Control.PauseAsync(TimeSpan.Zero));
    }

    [Fact]
    public async Task Pause_does_not_touch_the_manual_timer()
    {
        var topic = await _app.TopicAsync("globex");
        await _app.Control.StartTimerAsync(topic.Id, null, null);

        await _app.Control.PauseAsync(null);

        Assert.NotNull(_app.Control.Status.RunningTimer);
    }

    [Fact]
    public async Task Private_mode_is_persisted_in_settings()
    {
        var changes = CaptureChanges();

        await _app.Control.SetPrivateModeAsync(true);
        Assert.True((await _app.Settings.GetAsync()).PrivateMode);
        Assert.True(_app.Control.Status.PrivateMode);

        await _app.Control.SetPrivateModeAsync(false);
        Assert.False((await _app.Settings.GetAsync()).PrivateMode);
        Assert.Equal([AppChange.PrivateMode, AppChange.PrivateMode], changes);
    }

    [Fact]
    public async Task Pin_and_unpin()
    {
        var topic = await _app.TopicAsync("acme");

        var pin = await _app.Control.PinAsync(topic.Id, "czekam na serwis");
        var again = await _app.Control.PinAsync(topic.Id);
        Assert.Equal(pin.Id, again.Id);
        Assert.Single(_app.Control.Status.ActivePins);

        _app.Clock.Advance(TimeSpan.FromMinutes(20));
        await _app.Control.UnpinAsync(topic.Id);
        Assert.Empty(_app.Control.Status.ActivePins);
        var stored = (await _app.Pins.GetAsync(T0, T0 + TimeSpan.FromHours(1))).Single();
        Assert.Equal(T0 + TimeSpan.FromMinutes(20), stored.EndUtc);
    }

    [Fact]
    public async Task Tick_expires_pins_after_the_maximum()
    {
        var topic = await _app.TopicAsync("acme");
        await _app.Control.PinAsync(topic.Id);

        _app.Clock.Advance(TimeSpan.FromMinutes(new TrackerSettings().PinMaxMinutes + 1));
        await _app.Control.TickAsync();

        Assert.Empty(_app.Control.Status.ActivePins);
        var stored = (await _app.Pins.GetAsync(T0, _app.Clock.UtcNow)).Single();
        Assert.Equal(T0 + TimeSpan.FromMinutes(new TrackerSettings().PinMaxMinutes), stored.EndUtc);
    }

    [Fact]
    public async Task Recent_topics_come_from_manual_entries_and_pins_most_recent_first()
    {
        var a = await _app.TopicAsync("acme");
        var b = await _app.TopicAsync("globex");
        var c = await _app.TopicAsync("initech");
        var archived = await _app.TopicAsync("stary");
        await _app.Topics.UpdateAsync(archived with { Archived = true });
        await _app.TopicAsync("nieużywany");

        await _app.Manual.CreateAsync(new ManualEntry { TopicId = a.Id, StartUtc = T0.AddHours(-5), EndUtc = T0.AddHours(-4) });
        await _app.Manual.CreateAsync(new ManualEntry { TopicId = b.Id, StartUtc = T0.AddHours(-3), EndUtc = T0.AddHours(-2) });
        await _app.Manual.CreateAsync(new ManualEntry { TopicId = archived.Id, StartUtc = T0.AddHours(-2), EndUtc = T0.AddHours(-1) });
        await _app.Pins.StartAsync(c.Id, null, T0.AddHours(-6));

        var recent = await _app.Control.GetRecentTopicsAsync(10);
        var limited = await _app.Control.GetRecentTopicsAsync(2);

        Assert.Equal(["initech", "globex", "acme"], recent.Select(t => t.Name));
        Assert.Equal(2, limited.Count);
    }

    [Fact]
    public async Task Initialize_loads_state_from_storage()
    {
        var topic = await _app.TopicAsync("acme");
        await _app.Manual.CreateAsync(new ManualEntry { TopicId = topic.Id, StartUtc = T0, Origin = ManualEntryOrigin.Timer });
        await _app.Settings.SaveAsync(new TrackerSettings { PrivateMode = true });

        await _app.Control.InitializeAsync();

        Assert.NotNull(_app.Control.Status.RunningTimer);
        Assert.True(_app.Control.Status.PrivateMode);
        Assert.True(_app.Control.Status.IsDemo);
    }
}

using WorkTrace.App.Demo;
using WorkTrace.App.Services;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests;

public sealed class FormTests
{
    private static readonly TimeZoneInfo Zone = TestApp.Zone;

    [Theory]
    [InlineData("90", 90)]
    [InlineData("1:30", 90)]
    [InlineData("0:05", 5)]
    [InlineData("1,5h", 90)]
    [InlineData("1.5 h", 90)]
    [InlineData("2h 15m", 135)]
    [InlineData("45m", 45)]
    [InlineData("45 min", 45)]
    public void Duration_text_parses(string text, int minutes)
    {
        Assert.True(DurationText.TryParse(text, out var duration));
        Assert.Equal(TimeSpan.FromMinutes(minutes), duration);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("abc")]
    [InlineData("1:75")]
    [InlineData("-5")]
    public void Duration_text_rejects(string text)
    {
        Assert.False(DurationText.TryParse(text, out _));
    }

    [Fact]
    public void Manual_entry_from_to_in_local_time()
    {
        var form = new ManualEntryForm { TopicId = 3, Date = new DateOnly(2026, 11, 23), From = new TimeOnly(9, 0), To = new TimeOnly(10, 30), Activity = " lutowanie " };

        Assert.Null(form.TryBuild(Zone, DateTimeOffset.UtcNow, out var entry));
        Assert.Equal(new DateTimeOffset(2026, 11, 23, 8, 0, 0, TimeSpan.Zero), entry.StartUtc);
        Assert.Equal(TimeSpan.FromMinutes(90), entry.EndUtc - entry.StartUtc);
        Assert.Equal("lutowanie", entry.Activity);
        Assert.Equal(ManualEntryOrigin.Retro, entry.Origin);
    }

    [Fact]
    public void Manual_entry_with_duration_and_validation()
    {
        var form = new ManualEntryForm { Date = new DateOnly(2026, 11, 23), From = new TimeOnly(22, 0), UseDuration = true, Duration = "3:00" };
        Assert.Null(form.TryBuild(Zone, DateTimeOffset.UtcNow, out var entry));
        Assert.Equal(TimeSpan.FromHours(3), entry.EndUtc - entry.StartUtc);

        form.Duration = "nic";
        Assert.NotNull(form.TryBuild(Zone, DateTimeOffset.UtcNow, out _));

        var backwards = new ManualEntryForm { Date = new DateOnly(2026, 11, 23), From = new TimeOnly(10, 0), To = new TimeOnly(9, 0) };
        Assert.NotNull(backwards.TryBuild(Zone, DateTimeOffset.UtcNow, out _));

        var toMidnight = new ManualEntryForm { Date = new DateOnly(2026, 11, 23), From = new TimeOnly(23, 0), To = TimeOnly.MinValue };
        Assert.Null(toMidnight.TryBuild(Zone, DateTimeOffset.UtcNow, out var late));
        Assert.Equal(TimeSpan.FromHours(1), late.EndUtc - late.StartUtc);
    }

    [Fact]
    public void Manual_entry_round_trips_and_keeps_running_entries_open()
    {
        var running = new ManualEntry { Id = 5, TopicId = 1, StartUtc = new DateTimeOffset(2026, 11, 23, 8, 0, 0, TimeSpan.Zero), Origin = ManualEntryOrigin.Timer };
        var form = ManualEntryForm.FromEntry(running, Zone);

        Assert.True(form.IsRunning);
        Assert.Equal(new TimeOnly(9, 0), form.From);
        Assert.Null(form.TryBuild(Zone, running.StartUtc.AddHours(1), out var rebuilt));
        Assert.Null(rebuilt.EndUtc);
        Assert.Equal(ManualEntryOrigin.Timer, rebuilt.Origin);
        Assert.Equal(5, rebuilt.Id);
    }

    [Fact]
    public void Settings_form_round_trips_and_validates()
    {
        var settings = new TrackerSettings { ForegroundWeight = 0.6, ManualTimerHotkey = "ctrl+shift+k", DisabledCollectors = ["office"] };
        var form = SettingsForm.From(settings);

        Assert.Empty(form.Validate());
        Assert.False(form.IsCollectorEnabled("office"));
        form.SetCollectorEnabled("office", true);
        form.SetCollectorEnabled("network", false);
        form.Activities = "lutowanie, montaż; lutowanie, pomiary";
        var saved = form.ToSettings();

        Assert.Equal(0.6, saved.ForegroundWeight, 3);
        Assert.Equal("Ctrl+Shift+K", saved.ManualTimerHotkey);
        Assert.Equal(["network"], saved.DisabledCollectors);
        Assert.Equal(["lutowanie", "montaż", "pomiary"], saved.Activities);

        form.ManualTimerHotkey = "T";
        form.ModelSuggestThresholdPercent = 95;
        form.DashboardPort = 80;
        var errors = form.Validate();
        Assert.Equal(3, errors.Count);
    }

    [Fact]
    public void Topic_form_rejects_cycles_and_duplicate_siblings()
    {
        var tree = new TopicTree(
        [
            new Topic { Id = 1, Name = "acme" },
            new Topic { Id = 2, Name = "Projekt", ParentId = 1 },
            new Topic { Id = 3, Name = "Zadanie", ParentId = 2 },
        ]);

        Assert.NotNull(new TopicForm { Id = 1, Name = "acme", ParentId = 3 }.Validate(tree));
        Assert.NotNull(new TopicForm { Name = "projekt", ParentId = 1 }.Validate(tree));
        Assert.NotNull(new TopicForm { Name = " " }.Validate(tree));
        Assert.NotNull(new TopicForm { Name = "x", DecayMinutes = 0 }.Validate(tree));
        Assert.NotNull(new TopicForm { Name = "x", Color = "red" }.Validate(tree));
        Assert.Null(new TopicForm { Id = 3, Name = "Zadanie", ParentId = 1, Color = "#aabbcc" }.Validate(tree));
    }

    [Fact]
    public void Summarizer_splits_at_local_midnight_and_rounds()
    {
        var start = new DateTimeOffset(2026, 11, 23, 22, 30, 0, TimeSpan.Zero); // 23:30 local
        var slice = new AllocationSlice
        {
            StartUtc = start,
            EndUtc = start.AddHours(1),
            Bucket = AllocationBucket.Topic,
            TopicId = 1,
            IsForeground = true,
            WeightedShare = 1,
            EqualShare = 1,
            FullShare = 1,
            ForegroundOnlyShare = 1,
        };

        var summarizer = new WorkTrace.Core.Allocation.AllocationSummarizer();
        var totals = summarizer.Summarize(new AllocationResult([slice], [], []), AllocationMode.Weighted, Zone, new RoundingRule(20, RoundUp: true))
            .OrderBy(t => t.Day).ToList();

        Assert.Equal(2, totals.Count);
        Assert.Equal(new DateOnly(2026, 11, 23), totals[0].Day);
        Assert.Equal(TimeSpan.FromMinutes(40), totals[0].Duration);
        Assert.Equal(TimeSpan.FromMinutes(30), totals[0].ForegroundDuration);
        Assert.Equal(TimeSpan.FromMinutes(40), totals[1].Duration);

        var half = slice with { EndUtc = start.AddMinutes(7.5) };
        var nearest = summarizer.Summarize(new AllocationResult([half], [], []), AllocationMode.Weighted, Zone, new RoundingRule(15));
        Assert.Equal(TimeSpan.FromMinutes(15), nearest.Single().Duration);
    }
}

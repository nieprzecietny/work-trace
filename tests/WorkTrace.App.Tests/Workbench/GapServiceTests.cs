using WorkTrace.App.Services;
using WorkTrace.App.Workbench;
using WorkTrace.Core.Model;
using static WorkTrace.App.Tests.Workbench.WorkbenchHost;

namespace WorkTrace.App.Tests.Workbench;

public sealed class GapServiceTests
{
    /// <summary>acme work 09:00–10:00, locked 10:00–10:30, acme again 10:30–11:00.</summary>
    private static async Task<(WorkbenchHost Host, Topic Acme, Topic Globex)> SetupAsync()
    {
        var host = await CreateAsync();
        var acme = await host.TopicAsync("acme");
        var globex = await host.TopicAsync("globex");
        var cad = Window("acmecad", "Projekt acme");
        await host.SnapAsync(At(9, 0), SessionState.Active, cad);
        await host.SnapAsync(At(10, 0), SessionState.Locked, null, cad);
        await host.SnapAsync(At(10, 30), SessionState.Active, cad);
        await host.SnapAsync(At(11, 0), SessionState.Active, cad);
        await host.StopAsync(At(11, 0));
        await host.Triage.AssignAsync((await host.SignalAsync(cad)).Id, acme.Id, null);
        return (host, acme, globex);
    }

    [Fact]
    public async Task Lists_the_gap_with_its_reason_and_the_topic_to_continue()
    {
        var (host, acme, _) = await SetupAsync();
        await using var _host = host;

        var view = await host.Gaps.GetAsync(Day.AddDays(-6), Day);

        var gap = Assert.Single(view.Gaps);
        Assert.Equal(At(10, 0), gap.StartUtc);
        Assert.Equal(At(10, 30), gap.EndUtc);
        Assert.Equal(GapReason.Locked, gap.Reason);
        Assert.Equal(acme.Id, gap.ContinueTopicId);
        Assert.Equal("acme", gap.ContinueTopicPath);
        Assert.Empty(view.Overlaps);
    }

    [Fact]
    public async Task No_continue_topic_when_the_foreground_before_the_gap_was_unassigned()
    {
        await using var host = await CreateAsync();
        var other = Window("acmecad", "Nieprzypisany rysunek");
        await host.SnapAsync(At(9, 0), SessionState.Active, other);
        await host.SnapAsync(At(10, 0), SessionState.Idle, null, other);
        await host.SnapAsync(At(10, 20), SessionState.Active, other);
        await host.StopAsync(At(10, 20));
        await host.Refresher.RefreshAsync();

        var gap = Assert.Single((await host.Gaps.GetAsync(Day, Day)).Gaps);

        Assert.Equal(GapReason.Idle, gap.Reason);
        Assert.Null(gap.ContinueTopicId);
    }

    [Fact]
    public async Task A_fully_assigned_gap_disappears_and_accrues_to_the_topic()
    {
        var (host, _, globex) = await SetupAsync();
        await using var _host = host;
        var gap = Assert.Single((await host.Gaps.GetAsync(Day, Day)).Gaps);

        var entry = await host.Gaps.AssignAsync(new GapAssignment(gap.StartUtc, gap.EndUtc, globex.Id, Activity: "telefon", Note: "rozmowa z globex"));

        Assert.Equal(ManualEntryOrigin.Gap, entry.Origin);
        Assert.Equal(gap.StartUtc, entry.StartUtc);
        Assert.Equal(gap.EndUtc, entry.EndUtc);
        Assert.Equal("telefon", entry.Activity);
        Assert.Empty((await host.Gaps.GetAsync(Day, Day)).Gaps);
        var today = await host.Today.GetAsync(Day, AllocationMode.Weighted);
        var row = today.Topics.Single(t => t.TopicId == globex.Id);
        Assert.Equal(TimeSpan.FromMinutes(30), row.Duration);
        Assert.Equal(TimeSpan.FromMinutes(30), row.Manual);
        Assert.Contains(AppChange.Data, host.Changes);
    }

    [Fact]
    public async Task A_partly_assigned_gap_shrinks()
    {
        var (host, acme, _) = await SetupAsync();
        await using var _host = host;
        var gap = Assert.Single((await host.Gaps.GetAsync(Day, Day)).Gaps);

        Assert.Null(host.Gaps.ResolveRange(gap, "10:00", "10:15:00", out var from, out var to));
        await host.Gaps.AssignAsync(new GapAssignment(gap.StartUtc, gap.EndUtc, acme.Id, from, to));

        var remaining = Assert.Single((await host.Gaps.GetAsync(Day, Day)).Gaps);
        Assert.Equal(At(10, 15), remaining.StartUtc);
        Assert.Equal(At(10, 30), remaining.EndUtc);
    }

    [Fact]
    public async Task A_break_dismisses_the_gap_without_accruing()
    {
        var (host, acme, _) = await SetupAsync();
        await using var _host = host;
        var gap = Assert.Single((await host.Gaps.GetAsync(Day, Day)).Gaps);

        var entry = await host.Gaps.AssignAsync(new GapAssignment(gap.StartUtc, gap.EndUtc, null));

        Assert.Null(entry.TopicId);
        Assert.Equal(ManualEntryOrigin.Gap, entry.Origin);
        Assert.Empty((await host.Gaps.GetAsync(Day, Day)).Gaps);
        var today = await host.Today.GetAsync(Day, AllocationMode.Weighted);
        Assert.Equal(TimeSpan.FromMinutes(90), today.Topics.Single(t => t.TopicId == acme.Id).Duration);
        Assert.Equal(TimeSpan.FromMinutes(90), today.Sum.Duration);
        Assert.Equal(TimeSpan.Zero, today.Sum.Manual);
    }

    [Fact]
    public async Task Assignment_is_clipped_to_the_gap_and_rejects_an_empty_range()
    {
        var (host, acme, _) = await SetupAsync();
        await using var _host = host;
        var gap = Assert.Single((await host.Gaps.GetAsync(Day, Day)).Gaps);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.Gaps.AssignAsync(new GapAssignment(gap.StartUtc, gap.EndUtc, acme.Id, At(11, 0), At(12, 0))));
        var entry = await host.Gaps.AssignAsync(new GapAssignment(gap.StartUtc, gap.EndUtc, acme.Id, At(9, 0), At(12, 0)));

        Assert.Equal(gap.StartUtc, entry.StartUtc);
        Assert.Equal(gap.EndUtc, entry.EndUtc);
    }

    [Fact]
    public async Task Recent_manual_topics_are_offered_most_recent_first()
    {
        var (host, acme, globex) = await SetupAsync();
        await using var _host = host;
        await host.Manual.CreateAsync(new ManualEntry { TopicId = acme.Id, StartUtc = At(7, 0), EndUtc = At(7, 30) });
        await host.Manual.CreateAsync(new ManualEntry { TopicId = globex.Id, StartUtc = At(8, 0), EndUtc = At(8, 30) });

        var view = await host.Gaps.GetAsync(Day, Day);

        Assert.Equal([globex.Id, acme.Id], view.RecentTopics.Select(t => t.Id).ToArray());
    }

    [Fact]
    public async Task Overlaps_are_listed_with_the_entry_topic()
    {
        var (host, _, globex) = await SetupAsync();
        await using var _host = host;
        var entry = await host.Manual.CreateAsync(new ManualEntry { TopicId = globex.Id, StartUtc = At(9, 0), EndUtc = At(9, 20) });

        var overlap = Assert.Single((await host.Gaps.GetAsync(Day, Day)).Overlaps);

        Assert.Equal(entry.Id, overlap.ManualEntryId);
        Assert.Equal("globex", overlap.EntryTopicPath);
        Assert.Equal(TimeSpan.FromMinutes(20), overlap.Duration);
    }

    [Fact]
    public async Task Range_inputs_accept_both_time_forms_and_cross_midnight()
    {
        await using var host = await CreateAsync();
        var gap = new GapRow(Local(Day, 23, 10).AddSeconds(17), Local(Day.AddDays(1), 0, 40), GapReason.Suspended, null, null);

        Assert.Null(host.Gaps.ResolveRange(gap, "23:30", "00:20:00", out var from, out var to));
        Assert.Equal(Local(Day, 23, 30), from);
        Assert.Equal(Local(Day.AddDays(1), 0, 20), to);

        // Untouched inputs keep the exact (unrounded) bounds.
        Assert.Null(host.Gaps.ResolveRange(gap, host.Gaps.InputValue(gap.StartUtc), host.Gaps.InputValue(gap.EndUtc), out from, out to));
        Assert.Equal(gap.StartUtc, from);
        Assert.Equal(gap.EndUtc, to);

        Assert.NotNull(host.Gaps.ResolveRange(gap, "x", "00:20", out _, out _));
        Assert.NotNull(host.Gaps.ResolveRange(gap, "00:30", "00:20", out _, out _));
    }

    [Fact]
    public void Time_text_accepts_hours_minutes_with_and_without_seconds()
    {
        Assert.True(TimeText.TryParse("09:05", out var a));
        Assert.Equal(new TimeOnly(9, 5), a);
        Assert.True(TimeText.TryParse("09:05:00", out var b));
        Assert.Equal(new TimeOnly(9, 5), b);
        Assert.True(TimeText.TryParse("23:59:30", out var c));
        Assert.Equal(new TimeOnly(23, 59, 30), c);
        Assert.False(TimeText.TryParse("25:00", out _));
        Assert.False(TimeText.TryParse("", out _));
        Assert.False(TimeText.TryParse(null, out _));
        Assert.Equal("07:30", TimeText.Format(new TimeOnly(7, 30, 45)));
    }
}

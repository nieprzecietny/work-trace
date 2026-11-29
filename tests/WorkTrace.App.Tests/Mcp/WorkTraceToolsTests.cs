using System.Text.Json;
using ModelContextProtocol;
using WorkTrace.App.Hosting;
using WorkTrace.App.Mcp;
using WorkTrace.App.Runtime;
using WorkTrace.App.Services;
using WorkTrace.App.Tests.Workbench;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using static WorkTrace.App.Tests.Workbench.WorkbenchHost;

namespace WorkTrace.App.Tests.Mcp;

/// <summary>
/// The MCP tools over synthetic data: what each level returns, what no level ever returns, and what the action
/// tools change.
/// </summary>
public sealed class WorkTraceToolsTests
{
    private const string SecretNote = "WTNOTE-wymiana-kondensatorow";
    private const string UnknownTitle = "WTUNKNOWN-pamietnik.txt";
    private const string IgnoredTitle = "WTIGNORED-odtwarzacz";
    private const string UnassignedTitle = "WTWORK-nieprzypisany-rysunek";
    private const string Host01 = "srv01.acme.example";

    private sealed class Fixture : IAsyncDisposable
    {
        public required WorkbenchHost Host { get; init; }
        public required WorkTraceTools Tools { get; init; }
        public required McpAuditLog Audit { get; init; }
        public required Topic Acme { get; init; }
        public required Topic Network { get; init; }
        public required Topic Globex { get; init; }

        public Task SwitchAsync(bool details = false, bool actions = false) =>
            Host.Settings.SaveAsync(new TrackerSettings { McpEnabled = true, McpDetails = details, McpActions = actions });

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    /// <summary>
    /// 09:00–10:00 an SSH session of acme / Modernizacja sieci, 10:00–10:30 locked, 10:30–11:00 a work window nobody
    /// assigned, 11:00–11:30 an untriaged window, 11:30–12:00 an ignored one, 12:00–12:30 private time; and a
    /// manual entry 14:00–15:00 on globex with a note.
    /// </summary>
    /// <param name="smuggle">
    /// Assigns the untriaged and the ignored window to the acme topic behind the pipeline's back: the worst case
    /// for the detail tool, which must still not name them.
    /// </param>
    private static async Task<Fixture> SetupAsync(bool smuggle = false)
    {
        var host = await CreateAsync();
        var acme = await host.TopicAsync("acme");
        var network = await host.TopicAsync("Modernizacja sieci", acme.Id);
        var globex = await host.TopicAsync("globex");

        var ssh = Ssh(Host01);
        var work = Window("acmecad", UnassignedTitle);
        var unknown = Window("notepad", UnknownTitle, PrivacyClass.Unknown);
        var ignored = Window("mediaplayer", IgnoredTitle, PrivacyClass.Ignored);
        var hidden = new NormalizedSignal
        {
            Identity = SignalKey.PrivatePlaceholder(SignalSource.Window),
            DisplayName = "(prywatne)",
            Privacy = PrivacyClass.Private,
        };

        await host.SnapAsync(At(9, 0), SessionState.Active, ssh);
        await host.SnapAsync(At(10, 0), SessionState.Locked, null, ssh);
        await host.SnapAsync(At(10, 30), SessionState.Active, work);
        await host.SnapAsync(At(11, 0), SessionState.Active, unknown);
        await host.SnapAsync(At(11, 30), SessionState.Active, ignored);
        await host.SnapAsync(At(12, 0), SessionState.Active, hidden);
        await host.SnapAsync(At(12, 30), SessionState.Active, hidden);
        await host.StopAsync(At(12, 30));
        await host.Triage.AssignAsync((await host.SignalAsync(ssh)).Id, network.Id, null);

        var all = (await host.Assignments.GetAllAsync()).ToList();
        foreach (var smuggled in smuggle ? new[] { unknown, ignored } : [])
        {
            var id = (await host.SignalAsync(smuggled)).Id;
            all.RemoveAll(a => a.SignalId == id);
            all.Add(new Assignment { SignalId = id, Disposition = Disposition.Topic, TopicId = acme.Id, Method = AssignmentMethod.Rule });
        }

        await host.Assignments.ReplaceAllAsync(all);
        await host.Manual.CreateAsync(new ManualEntry
        {
            TopicId = globex.Id,
            StartUtc = At(14, 0),
            EndUtc = At(15, 0),
            Activity = "lutowanie",
            Note = SecretNote,
            Origin = ManualEntryOrigin.Retro,
        });

        var audit = new McpAuditLog(host.Clock);
        var access = new McpAccess(new DatabaseMaintenance(host.DatabasePath), host.Settings, new DashboardEndpoint("t", 50000));
        var tools = new WorkTraceTools(
            host.Reports, host.Topics, host.Gaps, host.Manual, host.Tracking, host.Assignments, host.Settings, host.Control, host.Clock, access, audit);
        var fixture = new Fixture { Host = host, Tools = tools, Audit = audit, Acme = acme, Network = network, Globex = globex };
        await fixture.SwitchAsync();
        return fixture;
    }

    private static string Today => Day.ToString("yyyy-MM-dd");

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    private static void AssertNothingPrivate(string json)
    {
        Assert.DoesNotContain(UnknownTitle, json);
        Assert.DoesNotContain(IgnoredTitle, json);
        Assert.DoesNotContain("prywatne", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ignored", json, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(PrivacyClass.Business, false, true)]
    [InlineData(PrivacyClass.Unknown, false, false)]
    [InlineData(PrivacyClass.Ignored, false, false)]
    [InlineData(PrivacyClass.Private, false, false)]
    [InlineData(PrivacyClass.Private, true, false)]
    [InlineData(PrivacyClass.Business, true, false)]
    public void Only_a_business_signal_with_its_content_can_be_named(PrivacyClass privacy, bool placeholder, bool shareable)
    {
        var signal = new Signal
        {
            Id = 1,
            Identity = placeholder ? SignalKey.PrivatePlaceholder(SignalSource.Window) : new SignalKey(SignalSource.Window, "notepad", "x"),
            DisplayName = "x",
            Privacy = privacy,
            FirstSeenUtc = At(9, 0),
            LastSeenUtc = At(9, 0),
        };

        Assert.Equal(shareable, WorkTraceTools.IsShareable(signal));
    }

    [Fact]
    public async Task The_report_gives_hours_per_topic_and_one_number_for_unassigned_time()
    {
        await using var f = await SetupAsync();

        var json = await f.Tools.GetTimeReportAsync(Today, mode: "foreground_only");
        var report = Parse(json);

        var rows = report.GetProperty("topics").EnumerateArray().ToDictionary(row => row.GetProperty("path").GetString()!);
        Assert.Equal(["acme", "acme / Modernizacja sieci", "globex"], rows.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(1.0, rows["acme / Modernizacja sieci"].GetProperty("hours").GetDouble());
        Assert.Equal(1.0, rows["acme"].GetProperty("hours").GetDouble());
        Assert.Equal(0.0, rows["acme"].GetProperty("own_hours").GetDouble());
        Assert.Equal(1.0, rows["globex"].GetProperty("manual_hours").GetDouble());
        Assert.Equal(1.0, rows["globex"].GetProperty("by_day").GetProperty(Today).GetDouble());
        Assert.Equal(2.0, report.GetProperty("total_hours").GetDouble());
        Assert.Equal("foreground_only", report.GetProperty("mode").GetString());

        // The work window nobody assigned and the untriaged one: one hour, as a number only.
        Assert.Equal(1.0, report.GetProperty("unassigned_hours").GetDouble());
        AssertNothingPrivate(json);
        Assert.DoesNotContain(UnassignedTitle, json);
        Assert.DoesNotContain(Host01, json);
        Assert.DoesNotContain(SecretNote, json);
    }

    [Fact]
    public async Task The_timeline_shows_topics_and_unassigned_time_and_leaves_the_rest_out()
    {
        await using var f = await SetupAsync();

        var json = await f.Tools.GetDayTimelineAsync(Today);
        var periods = Parse(json).GetProperty("periods").EnumerateArray().ToList();

        Assert.Contains(periods, p => p.GetProperty("topic").GetString() == "acme / Modernizacja sieci"
            && p.GetProperty("start").GetString() == $"{Today}T09:00:00+01:00"
            && p.GetProperty("role").GetString() == "foreground");
        Assert.Contains(periods, p => p.GetProperty("topic").GetString() == "globex" && p.GetProperty("manual").GetBoolean());
        Assert.Contains(periods, p => p.GetProperty("topic").GetString() == "(unassigned)");

        // Nothing starts in the ignored and private part of the day (11:30–12:30).
        Assert.DoesNotContain(periods, p => string.CompareOrdinal(p.GetProperty("start").GetString(), $"{Today}T11:30") >= 0
            && string.CompareOrdinal(p.GetProperty("start").GetString(), $"{Today}T12:30") < 0);
        AssertNothingPrivate(json);
        Assert.DoesNotContain(Host01, json);
    }

    [Fact]
    public async Task Topic_activity_is_refused_until_the_details_switch_is_on()
    {
        await using var f = await SetupAsync();

        var refused = await Assert.ThrowsAsync<McpException>(() => f.Tools.GetTopicActivityAsync(f.Acme.Id, Today));

        Assert.Equal(WorkTraceTools.DetailsOff, refused.Message);
        var call = Assert.Single(f.Audit.Recent());
        Assert.Equal(("get_topic_activity", McpCallKind.Details, false), (call.Tool, call.Kind, call.Allowed));
    }

    [Fact]
    public async Task Topic_activity_names_only_business_signals_even_when_others_are_assigned_to_the_topic()
    {
        await using var f = await SetupAsync(smuggle: true);
        await f.SwitchAsync(details: true);

        var json = await f.Tools.GetTopicActivityAsync(f.Acme.Id, Today);
        var signals = Parse(json).GetProperty("signals").EnumerateArray().ToList();

        var only = Assert.Single(signals);
        Assert.Equal("ssh", only.GetProperty("source").GetString());
        Assert.Equal($"ops@{Host01}", only.GetProperty("name").GetString());
        Assert.Equal("acme / Modernizacja sieci", only.GetProperty("topic").GetString());
        Assert.Equal(60, only.GetProperty("focused_minutes").GetInt32());
        Assert.True(only.GetProperty("open_minutes").GetInt32() >= 60);
        AssertNothingPrivate(json);

        // Without subtopics the client topic itself has nothing that may be named.
        var own = Parse(await f.Tools.GetTopicActivityAsync(f.Acme.Id, Today, include_subtopics: false));
        Assert.Empty(own.GetProperty("signals").EnumerateArray());

        var unknownTopic = await Assert.ThrowsAsync<McpException>(() => f.Tools.GetTopicActivityAsync(987654, Today));
        Assert.Contains("list_topics", unknownTopic.Message);
    }

    [Fact]
    public async Task Manual_entries_come_without_their_text_until_the_details_switch_is_on()
    {
        await using var f = await SetupAsync();

        var plain = await f.Tools.ListManualEntriesAsync(Today);
        var entry = Assert.Single(Parse(plain).GetProperty("entries").EnumerateArray());
        Assert.Equal("globex", entry.GetProperty("topic").GetString());
        Assert.Equal(60, entry.GetProperty("minutes").GetInt32());
        Assert.Equal("retro", entry.GetProperty("origin").GetString());
        Assert.False(entry.TryGetProperty("note", out _));
        Assert.False(entry.TryGetProperty("activity", out _));
        Assert.DoesNotContain(SecretNote, plain);

        await f.SwitchAsync(details: true);
        var detailed = Assert.Single(Parse(await f.Tools.ListManualEntriesAsync(Today)).GetProperty("entries").EnumerateArray());
        Assert.Equal(SecretNote, detailed.GetProperty("note").GetString());
        Assert.Equal("lutowanie", detailed.GetProperty("activity").GetString());
        Assert.Equal([McpCallKind.Details, McpCallKind.Read], f.Audit.Recent().Select(call => call.Kind));
    }

    [Fact]
    public async Task Every_action_is_refused_until_the_actions_switch_is_on()
    {
        await using var f = await SetupAsync();
        await f.SwitchAsync(details: true);
        var before = (await f.Host.Manual.GetAsync(At(0, 0), At(23, 59))).Count;

        var calls = new Func<Task<string>>[]
        {
            () => f.Tools.StartTimerAsync(f.Acme.Id),
            () => f.Tools.StopTimerAsync(),
            () => f.Tools.AddManualEntryAsync(f.Acme.Id, $"{Today}T15:00", $"{Today}T16:00"),
            () => f.Tools.AssignGapAsync($"{Today}T10:00", $"{Today}T10:30", f.Acme.Id),
            () => f.Tools.PinTopicAsync(f.Acme.Id),
            () => f.Tools.UnpinTopicAsync(f.Acme.Id),
        };
        foreach (var call in calls)
        {
            Assert.Equal(WorkTraceTools.ActionsOff, (await Assert.ThrowsAsync<McpException>(call)).Message);
        }

        Assert.Equal(before, (await f.Host.Manual.GetAsync(At(0, 0), At(23, 59))).Count);
        Assert.Null(f.Host.Control.Status.RunningTimer);
        Assert.Empty(f.Host.Control.Status.ActivePins);
        Assert.All(f.Audit.Recent(), call => Assert.False(call.Allowed));
        Assert.Equal(calls.Length, f.Audit.Total);
    }

    [Fact]
    public async Task The_timer_is_started_and_stopped_through_the_running_app()
    {
        await using var f = await SetupAsync();
        await f.SwitchAsync(actions: true);
        f.Host.Changes.Clear();

        var started = Parse(await f.Tools.StartTimerAsync(f.Network.Id, "montaż", "szafa rack")).GetProperty("started");
        Assert.Equal("acme / Modernizacja sieci", started.GetProperty("topic").GetString());
        Assert.True(started.GetProperty("running").GetBoolean());
        Assert.Equal(f.Network.Id, f.Host.Control.Status.RunningTimer!.TopicId);
        Assert.Contains(f.Host.Changes, change => change.HasFlag(AppChange.ManualTimer));

        var status = Parse(await f.Tools.GetStatusAsync());
        Assert.Equal(f.Network.Id, status.GetProperty("running_timer").GetProperty("topic_id").GetInt64());
        Assert.False(status.GetProperty("running_timer").TryGetProperty("note", out _));
        Assert.True(status.GetProperty("access").GetProperty("actions").GetBoolean());
        Assert.False(status.GetProperty("access").GetProperty("details").GetBoolean());

        f.Host.Clock.UtcNow += TimeSpan.FromMinutes(30);
        var stopped = Parse(await f.Tools.StopTimerAsync()).GetProperty("stopped");
        Assert.Equal(30, stopped.GetProperty("minutes").GetInt32());
        Assert.Null(f.Host.Control.Status.RunningTimer);

        var again = Parse(await f.Tools.StopTimerAsync());
        Assert.Equal(JsonValueKind.String, again.GetProperty("message").ValueKind);
    }

    [Fact]
    public async Task An_away_period_is_booked_on_a_topic_in_part_and_the_rest_as_a_break()
    {
        await using var f = await SetupAsync();
        await f.SwitchAsync(actions: true);

        var gap = Assert.Single(Parse(await f.Tools.ListGapsAsync(Today, Today)).GetProperty("gaps").EnumerateArray());
        Assert.Equal($"{Today}T10:00:00+01:00", gap.GetProperty("start").GetString());
        Assert.Equal(30, gap.GetProperty("minutes").GetInt32());
        Assert.Equal("locked", gap.GetProperty("reason").GetString());
        Assert.Equal("acme / Modernizacja sieci", gap.GetProperty("suggested_topic").GetString());

        var outside = await Assert.ThrowsAsync<McpException>(() => f.Tools.AssignGapAsync($"{Today}T16:00", $"{Today}T16:30", f.Acme.Id));
        Assert.Contains("list_gaps", outside.Message);
        await Assert.ThrowsAsync<McpException>(() => f.Tools.AssignGapAsync($"{Today}T10:00", $"{Today}T10:30"));
        await Assert.ThrowsAsync<McpException>(() => f.Tools.AssignGapAsync($"{Today}T10:00", $"{Today}T10:30", f.Acme.Id, is_break: true));

        var booked = Parse(await f.Tools.AssignGapAsync(gap.GetProperty("start").GetString()!, $"{Today}T10:20", f.Network.Id)).GetProperty("created");
        Assert.Equal(20, booked.GetProperty("minutes").GetInt32());
        Assert.Equal("gap", booked.GetProperty("origin").GetString());

        var rest = Parse(await f.Tools.AssignGapAsync($"{Today}T10:20", $"{Today}T10:30", is_break: true)).GetProperty("created");
        Assert.True(rest.GetProperty("break").GetBoolean());

        var entries = await f.Host.Manual.GetAsync(At(10, 0), At(10, 30));
        Assert.Equal([(f.Network.Id, At(10, 0), At(10, 20)), (null, At(10, 20), At(10, 30))],
            entries.OrderBy(e => e.StartUtc).Select(e => (e.TopicId, e.StartUtc, e.EndUtc!.Value)));
        Assert.All(entries, e => Assert.Equal(ManualEntryOrigin.Gap, e.Origin));
        Assert.Empty(Parse(await f.Tools.ListGapsAsync(Today, Today)).GetProperty("gaps").EnumerateArray());
    }

    [Fact]
    public async Task A_manual_entry_must_be_a_finished_period_on_an_existing_topic()
    {
        await using var f = await SetupAsync();
        await f.SwitchAsync(actions: true);

        // The clock stands at 18:00.
        var future = await Assert.ThrowsAsync<McpException>(() => f.Tools.AddManualEntryAsync(f.Acme.Id, $"{Today}T17:30", $"{Today}T18:30"));
        Assert.Contains("future", future.Message);
        await Assert.ThrowsAsync<McpException>(() => f.Tools.AddManualEntryAsync(f.Acme.Id, $"{Today}T16:00", $"{Today}T15:00"));
        await Assert.ThrowsAsync<McpException>(() => f.Tools.AddManualEntryAsync(f.Acme.Id, "2026-02-28T10:00", $"{Today}T10:00"));
        await Assert.ThrowsAsync<McpException>(() => f.Tools.AddManualEntryAsync(f.Acme.Id, "yesterday at ten", $"{Today}T10:00"));
        var missing = await Assert.ThrowsAsync<McpException>(() => f.Tools.AddManualEntryAsync(987654, $"{Today}T16:00", $"{Today}T17:00"));
        Assert.Equal("Wybrany temat nie istnieje.", missing.Message);

        var created = Parse(await f.Tools.AddManualEntryAsync(f.Acme.Id, $"{Today}T16:00", $"{Today}T17:15+01:00", "pomiary", "oscyloskop")).GetProperty("created");
        Assert.Equal(75, created.GetProperty("minutes").GetInt32());
        Assert.Equal("oscyloskop", created.GetProperty("note").GetString());

        var stored = Assert.Single(await f.Host.Manual.GetAsync(At(16, 0), At(17, 15)));
        Assert.Equal((f.Acme.Id, At(16, 0), At(17, 15), ManualEntryOrigin.Retro), (stored.TopicId!.Value, stored.StartUtc, stored.EndUtc!.Value, stored.Origin));
        Assert.Contains(AppChange.Data, f.Host.Changes);
    }

    [Fact]
    public async Task A_topic_is_pinned_and_unpinned()
    {
        await using var f = await SetupAsync();
        await f.SwitchAsync(actions: true);

        await f.Tools.PinTopicAsync(f.Globex.Id, "czekam na dostawę");
        var waiting = Assert.Single(Parse(await f.Tools.GetStatusAsync()).GetProperty("waiting_on").EnumerateArray());
        Assert.Equal("globex", waiting.GetProperty("topic").GetString());

        await f.Tools.UnpinTopicAsync(f.Globex.Id);
        Assert.Empty(f.Host.Control.Status.ActivePins);
    }

    [Fact]
    public async Task Topics_are_listed_with_ids_and_paths_and_bad_ranges_are_refused()
    {
        await using var f = await SetupAsync();
        await f.Host.Topics.UpdateAsync(f.Globex with { Archived = true });

        var listed = Parse(await f.Tools.ListTopicsAsync()).GetProperty("topics").EnumerateArray().Select(t => t.GetProperty("path").GetString()).ToList();
        var withArchived = Parse(await f.Tools.ListTopicsAsync(include_archived: true)).GetProperty("topics").EnumerateArray().ToList();

        Assert.Equal(["acme", "acme / Modernizacja sieci"], listed);
        Assert.Equal(3, withArchived.Count);
        Assert.True(withArchived.Single(t => t.GetProperty("path").GetString() == "globex").GetProperty("archived").GetBoolean());

        await Assert.ThrowsAsync<McpException>(() => f.Tools.GetTimeReportAsync("02.03.2026"));
        await Assert.ThrowsAsync<McpException>(() => f.Tools.GetTimeReportAsync(Today, "2026-03-01"));
        await Assert.ThrowsAsync<McpException>(() => f.Tools.GetTimeReportAsync("2025-01-01", Today));
        await Assert.ThrowsAsync<McpException>(() => f.Tools.GetTimeReportAsync(Today, mode: "fair"));
    }

    [Fact]
    public async Task Every_call_is_recorded_with_what_was_asked_and_never_with_what_was_returned()
    {
        await using var f = await SetupAsync();
        await f.SwitchAsync(details: true);

        await f.Tools.GetTimeReportAsync(Today);
        await f.Tools.GetTopicActivityAsync(f.Acme.Id, Today);

        var calls = f.Audit.Recent();
        Assert.Equal(["get_topic_activity", "get_time_report"], calls.Select(call => call.Tool));
        Assert.Equal("raport 02.03.2026: 3 tematów", calls[1].Summary);
        Assert.Contains("acme", calls[0].Summary);
        Assert.All(calls, call => Assert.DoesNotContain(Host01, call.Summary));
        Assert.All(calls, call => Assert.Equal(f.Host.Clock.UtcNow, call.AtUtc));
    }

    [Fact]
    public void The_log_keeps_the_last_calls_only()
    {
        var log = new McpAuditLog(new WorkbenchClock(At(9, 0)));
        var raised = 0;
        log.Changed += (_, _) => raised++;

        for (var i = 0; i < McpAuditLog.Capacity + 5; i++)
        {
            log.Record("get_status", McpCallKind.Read, $"nr {i}");
        }

        Assert.Equal(McpAuditLog.Capacity, log.Recent().Count);
        Assert.Equal($"nr {McpAuditLog.Capacity + 4}", log.Recent(1).Single().Summary);
        Assert.Equal(McpAuditLog.Capacity + 5, log.Total);
        Assert.Equal(McpAuditLog.Capacity + 5, raised);
    }
}

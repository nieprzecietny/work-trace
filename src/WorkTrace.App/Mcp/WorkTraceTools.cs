using System.ComponentModel;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using WorkTrace.App.Reports;
using WorkTrace.App.Services;
using WorkTrace.App.Workbench;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Mcp;

/// <summary>
/// The MCP tools. Three levels, each behind its own switch in the settings:
/// <list type="bullet">
/// <item>reading (the endpoint itself): topics, hours, timeline, gaps, manual entries without their text;</item>
/// <item>details: names of business signals assigned to topics, activity and note of manual entries;</item>
/// <item>actions: manual timer, manual entries, gaps, pins. Nothing is ever deleted or edited.</item>
/// </list>
/// Whatever a tool returns leaves the machine with the assistant's conversation, so the rules are strict and
/// do not depend on the switches: private and ignored time is not reported, not even as a duration; signals that
/// are private, ignored, expired or still waiting for triage are never named (<see cref="IsShareable"/>); rules
/// and the builtin lists are not exposed at all. Every call is recorded in <see cref="McpAuditLog"/>.
/// </summary>
/// <remarks>
/// The parameter names of the tool methods are the argument names an assistant sees, so they are written in
/// snake_case like the fields of the results (<c>topic_id</c>), against the usual C# style.
/// </remarks>
[McpServerToolType]
public sealed class WorkTraceTools(
    IReportService reports,
    ITopicStore topics,
    IGapService gaps,
    IManualEntryStore manual,
    ITrackingStore tracking,
    IAssignmentStore assignments,
    ISettingsStore settings,
    IAppControl control,
    IClock clock,
    McpAccess access,
    McpAuditLog audit)
{
    public const int MaxReportDays = 366;
    public const int MaxTimelineSlices = 500;
    public const int DefaultActivityRows = 50;
    public const int MaxActivityRows = 200;

    internal const string DetailsOff =
        "Details are switched off in WorkTrace. The user can switch them on in the WorkTrace dashboard: Ustawienia → Asystent AI (MCP) → Szczegóły.";

    internal const string ActionsOff =
        "Actions are switched off in WorkTrace. The user can switch them on in the WorkTrace dashboard: Ustawienia → Asystent AI (MCP) → Akcje.";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly string[] MomentFormatsWithOffset = ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mmzzz", "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm'Z'"];
    private static readonly string[] MomentFormatsLocal = ["yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm"];

    private TimeZoneInfo Zone => reports.Zone;

    /// <summary>
    /// True when a signal's name may be given to an assistant: a business signal with its content intact.
    /// Private, ignored, untriaged (Unknown) and placeholder signals never qualify.
    /// </summary>
    public static bool IsShareable(Signal signal) => signal.Privacy == PrivacyClass.Business && !signal.Identity.IsPlaceholder;

    // ---------------------------------------------------------------------------------------------------------
    // Reading: topics and hours.
    // ---------------------------------------------------------------------------------------------------------

    [McpServerTool(Name = "get_status", Title = "Current status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Current state of WorkTrace: local time and time zone, whether tracking is paused, the running manual timer, the topics the user is waiting on (pins), how many away periods of the last 7 days are still unassigned, and which optional access levels (details, actions) the user has switched on.")]
    public async Task<string> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var permissions = await access.GetPermissionsAsync(cancellationToken);
        var status = control.Status;
        var tree = await TreeAsync(cancellationToken);
        var timer = status.RunningTimer;
        var openGaps = await gaps.CountRecentAsync(ct: cancellationToken);

        audit.Record("get_status", McpCallKind.Read, "stan aplikacji");
        return Serialize(new
        {
            Now = Local(clock.UtcNow),
            TimeZone = Zone.Id,
            Tracking = status.IsPaused ? "paused" : "active",
            PausedUntil = status.PausedUntilUtc is { } until ? Local(until) : null,
            RunningTimer = timer is null
                ? null
                : new
                {
                    timer.TopicId,
                    Topic = timer.TopicId is { } id ? tree.PathOf(id) : null,
                    Since = Local(timer.StartUtc),
                    Activity = permissions.Details ? timer.Activity : null,
                    Note = permissions.Details ? timer.Note : null,
                },
            WaitingOn = status.ActivePins.Select(pin => new { pin.TopicId, Topic = tree.PathOf(pin.TopicId), Since = Local(pin.StartUtc) }),
            UnassignedAwayPeriodsLast7Days = openGaps,
            Access = new { permissions.Details, permissions.Actions },
        });
    }

    [McpServerTool(Name = "list_topics", Title = "Topics", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("The billing tree: clients, projects and tasks with their ids. A path reads 'client / project / task'. Use the ids with the other tools.")]
    public async Task<string> ListTopicsAsync(
        [Description("Also return archived topics. Default false.")] bool include_archived = false,
        CancellationToken cancellationToken = default)
    {
        var tree = await TreeAsync(cancellationToken);
        var rows = tree.Flatten(topic => include_archived || !topic.Archived)
            .Select(x => new
            {
                TopicId = x.Topic.Id,
                x.Topic.ParentId,
                Path = tree.PathOf(x.Topic.Id),
                x.Topic.Code,
                x.Topic.Billable,
                Archived = x.Topic.Archived ? true : (bool?)null,
            })
            .ToList();

        audit.Record("list_topics", McpCallKind.Read, $"lista tematów: {rows.Count}");
        return Serialize(new { Topics = rows });
    }

    [McpServerTool(Name = "get_time_report", Title = "Time report", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Hours per topic for a range of local days, as on the WorkTrace report page. A parent topic's 'hours' include its subtopics; 'own_hours' are the topic alone. 'by_day' lists only days with time. Time that is not assigned to any topic yet is given as one number; private and ignored time is not reported.")]
    public async Task<string> GetTimeReportAsync(
        [Description("First local day, YYYY-MM-DD. Default: today.")] string? from = null,
        [Description("Last local day (inclusive), YYYY-MM-DD. Default: the same as 'from'.")] string? to = null,
        [Description("How parallel threads share time: 'weighted' (foreground gets most, background threads split the rest), 'equal', 'full' (every active thread gets the whole time) or 'foreground_only'. Default: the user's setting.")] string? mode = null,
        CancellationToken cancellationToken = default)
    {
        var (first, last) = Range(from, to);
        var current = await settings.GetAsync(cancellationToken);
        var chosen = ParseMode(mode) ?? current.DefaultMode;
        var report = await reports.BuildAsync(new ReportRequest(first, last, chosen, new RoundingRule(current.RoundingMinutes)), cancellationToken);

        var rows = report.TopicRows
            .Where(row => row.Total > TimeSpan.Zero)
            .Select(row => new
            {
                row.TopicId,
                row.Path,
                row.Code,
                row.Billable,
                Hours = Hours(row.Total),
                OwnHours = Hours(row.Own),
                ManualHours = row.Manual > TimeSpan.Zero ? Hours(row.Manual) : (double?)null,
                ByDay = report.Days
                    .Select((day, index) => (day, time: row.Days[index]))
                    .Where(x => x.time > TimeSpan.Zero)
                    .ToDictionary(x => Day(x.day), x => Hours(x.time)),
            })
            .ToList();
        var unassigned = report.OtherRows.Where(row => row.Bucket == AllocationBucket.Unassigned).Aggregate(TimeSpan.Zero, (sum, row) => sum + row.Total);

        audit.Record("get_time_report", McpCallKind.Read, $"raport {Period(first, last)}: {rows.Count} tematów");
        return Serialize(new
        {
            From = Day(first),
            To = Day(last),
            Mode = ModeName(chosen),
            RoundingMinutes = current.RoundingMinutes > 0 ? current.RoundingMinutes : (int?)null,
            TotalHours = Hours(report.TopicTotal),
            BillableHours = Hours(report.BillableTotal),
            UnassignedHours = Hours(unassigned),
            Topics = rows,
        });
    }

    [McpServerTool(Name = "get_day_timeline", Title = "Timeline of a day", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("What was worked on when during one local day: periods with the topic, whether it was the foreground thread or a background thread (still open and recently touched, or pinned), whether it came from a manual entry, and its share of the period. Only topics and not-yet-assigned time appear; anything else is left out, so a hole is not necessarily a break.")]
    public async Task<string> GetDayTimelineAsync(
        [Description("Local day, YYYY-MM-DD. Default: today.")] string? date = null,
        [Description("Share mode, as in get_time_report. Default: the user's setting.")] string? mode = null,
        CancellationToken cancellationToken = default)
    {
        var day = ParseDay(date, "date") ?? Today();
        var chosen = ParseMode(mode) ?? (await settings.GetAsync(cancellationToken)).DefaultMode;
        var (fromUtc, toUtc) = reports.RangeOf(day, day);
        var result = await reports.AllocateAsync(fromUtc, toUtc, cancellationToken);
        var tree = await TreeAsync(cancellationToken);

        var slices = result.Slices
            .Where(slice => slice.Bucket is AllocationBucket.Topic or AllocationBucket.Unassigned && slice.Length > TimeSpan.Zero)
            .OrderBy(slice => slice.StartUtc)
            .ThenByDescending(slice => slice.IsForeground)
            .ToList();
        var rows = slices.Take(MaxTimelineSlices)
            .Select(slice => new
            {
                Start = Local(slice.StartUtc),
                End = Local(slice.EndUtc),
                slice.TopicId,
                Topic = slice.Bucket == AllocationBucket.Topic ? tree.PathOf(slice.TopicId) : "(unassigned)",
                Role = slice.IsForeground ? "foreground" : "background",
                Manual = slice.IsManual ? true : (bool?)null,
                Share = Math.Round(slice.ShareFor(chosen), 2),
            })
            .ToList();

        audit.Record("get_day_timeline", McpCallKind.Read, $"oś czasu {day.ToString("dd.MM.yyyy", Fmt.Pl)}: {rows.Count} odcinków");
        return Serialize(new
        {
            Date = Day(day),
            Mode = ModeName(chosen),
            Truncated = slices.Count > rows.Count ? true : (bool?)null,
            Periods = rows,
        });
    }

    [McpServerTool(Name = "list_gaps", Title = "Unassigned away periods", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Away periods (idle, locked screen or sleep) that nothing was booked on and no manual entry covers. 'suggested_topic' is the topic that was in the foreground right before the period, when there was one.")]
    public async Task<string> ListGapsAsync(
        [Description("First local day, YYYY-MM-DD. Default: six days before 'to'.")] string? from = null,
        [Description("Last local day (inclusive), YYYY-MM-DD. Default: today.")] string? to = null,
        CancellationToken cancellationToken = default)
    {
        var last = ParseDay(to, "to") ?? Today();
        var first = ParseDay(from, "from") ?? last.AddDays(-6);
        CheckRange(first, last);
        var view = await gaps.GetAsync(first, last, cancellationToken);
        var rows = view.Gaps
            .Select(gap => new
            {
                Start = Local(gap.StartUtc),
                End = Local(gap.EndUtc),
                Minutes = Minutes(gap.Duration),
                Reason = gap.Reason.ToString().ToLowerInvariant(),
                SuggestedTopicId = gap.ContinueTopicId,
                SuggestedTopic = gap.ContinueTopicPath,
            })
            .ToList();

        audit.Record("list_gaps", McpCallKind.Read, $"luki {Period(first, last)}: {rows.Count}");
        return Serialize(new { From = Day(first), To = Day(last), Gaps = rows });
    }

    [McpServerTool(Name = "list_manual_entries", Title = "Manual entries", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Manual entries (off-computer work, breaks, assigned away periods) overlapping a range of local days. An entry without a topic is a break; an entry without an end is the running timer. The kind of activity and the note are included only when the user switched details on.")]
    public async Task<string> ListManualEntriesAsync(
        [Description("First local day, YYYY-MM-DD. Default: today.")] string? from = null,
        [Description("Last local day (inclusive), YYYY-MM-DD. Default: the same as 'from'.")] string? to = null,
        CancellationToken cancellationToken = default)
    {
        var (first, last) = Range(from, to);
        var permissions = await access.GetPermissionsAsync(cancellationToken);
        var (fromUtc, toUtc) = reports.RangeOf(first, last);
        var tree = await TreeAsync(cancellationToken);
        var rows = (await manual.GetAsync(fromUtc, toUtc, cancellationToken))
            .OrderBy(entry => entry.StartUtc)
            .Select(entry => Entry(entry, tree, permissions.Details))
            .ToList();

        audit.Record(
            "list_manual_entries",
            permissions.Details ? McpCallKind.Details : McpCallKind.Read,
            $"wpisy ręczne {Period(first, last)}: {rows.Count}" + (permissions.Details ? " (z notatkami)" : ""));
        return Serialize(new { From = Day(first), To = Day(last), Entries = rows });
    }

    // ---------------------------------------------------------------------------------------------------------
    // Details: what stood behind a topic.
    // ---------------------------------------------------------------------------------------------------------

    [McpServerTool(Name = "get_topic_activity", Title = "What a topic's time was spent on", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("The work signals behind a topic in a range of local days: remote hosts, documents, folders, terminal folders, browser tabs and windows assigned to the topic, with the minutes they had focus and the minutes they were open. Needs the details switch. Only business signals are listed; private, ignored and not-yet-triaged ones never are.")]
    public async Task<string> GetTopicActivityAsync(
        [Description("Topic id from list_topics.")] long topic_id,
        [Description("First local day, YYYY-MM-DD. Default: today.")] string? from = null,
        [Description("Last local day (inclusive), YYYY-MM-DD. Default: the same as 'from'.")] string? to = null,
        [Description("Include the topic's subtopics. Default true.")] bool include_subtopics = true,
        [Description("Maximum number of signals, most focused first. Default 50, at most 200.")] int limit = DefaultActivityRows,
        CancellationToken cancellationToken = default)
    {
        await RequireAsync("get_topic_activity", McpCallKind.Details, cancellationToken);
        var (first, last) = Range(from, to);
        var tree = await TreeAsync(cancellationToken);
        if (tree.Find(topic_id) is null)
        {
            throw new McpException($"There is no topic with id {topic_id}. Use list_topics.");
        }

        var wanted = include_subtopics ? tree.SubtreeOf(topic_id) : new HashSet<long> { topic_id };
        var (fromUtc, toUtc) = reports.RangeOf(first, last);
        var usage = await tracking.GetUsageAsync(fromUtc, toUtc, cancellationToken);
        var signals = (await tracking.GetSignalsAsync([.. usage.Select(u => u.SignalId)], cancellationToken)).ToDictionary(signal => signal.Id);
        var topicOf = (await assignments.GetAllAsync(cancellationToken))
            .Where(assignment => !assignment.IsScoped)
            .GroupBy(assignment => assignment.SignalId)
            .ToDictionary(group => group.Key, group => group.Last());

        var matching = usage
            .Where(u => signals.TryGetValue(u.SignalId, out var signal)
                && IsShareable(signal)
                && topicOf.TryGetValue(u.SignalId, out var assignment)
                && assignment is { Disposition: Disposition.Topic, TopicId: { } assigned }
                && wanted.Contains(assigned))
            .OrderByDescending(u => u.Focused)
            .ThenByDescending(u => u.Present)
            .ToList();
        var rows = matching.Take(Math.Clamp(limit, 1, MaxActivityRows))
            .Select(u => new
            {
                Source = JsonNamingPolicy.SnakeCaseLower.ConvertName(signals[u.SignalId].Source.ToString()),
                Name = signals[u.SignalId].DisplayName,
                Topic = tree.PathOf(topicOf[u.SignalId].TopicId),
                FocusedMinutes = Minutes(u.Focused),
                OpenMinutes = Minutes(u.Present),
            })
            .ToList();

        audit.Record("get_topic_activity", McpCallKind.Details, $"szczegóły tematu „{tree.PathOf(topic_id)}” {Period(first, last)}: {rows.Count} pozycji");
        return Serialize(new
        {
            TopicId = topic_id,
            Topic = tree.PathOf(topic_id),
            From = Day(first),
            To = Day(last),
            Truncated = matching.Count > rows.Count ? true : (bool?)null,
            Signals = rows,
        });
    }

    // ---------------------------------------------------------------------------------------------------------
    // Actions.
    // ---------------------------------------------------------------------------------------------------------

    [McpServerTool(Name = "start_timer", Title = "Start the manual timer", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Starts the manual timer on a topic, for work away from the computer. A timer that is already running is stopped first. Needs the actions switch.")]
    public async Task<string> StartTimerAsync(
        [Description("Topic id from list_topics.")] long topic_id,
        [Description("Optional kind of activity, e.g. 'lutowanie', 'montaż', 'telefon'.")] string? activity = null,
        [Description("Optional note.")] string? note = null,
        CancellationToken cancellationToken = default)
    {
        await RequireAsync("start_timer", McpCallKind.Action, cancellationToken);
        var entry = await ApplyAsync(async () =>
        {
            await SignalLabeler.EnsureTopicAsync(topics, topic_id, cancellationToken);
            return await control.StartTimerAsync(topic_id, TopicForm.Blank(activity), TopicForm.Blank(note), cancellationToken);
        });

        var tree = await TreeAsync(cancellationToken);
        audit.Record("start_timer", McpCallKind.Action, $"start stopera: {tree.PathOf(topic_id)}");
        return Serialize(new { Started = Entry(entry, tree, details: true) });
    }

    [McpServerTool(Name = "stop_timer", Title = "Stop the manual timer", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Stops the running manual timer and returns the finished entry. Needs the actions switch.")]
    public async Task<string> StopTimerAsync(CancellationToken cancellationToken = default)
    {
        await RequireAsync("stop_timer", McpCallKind.Action, cancellationToken);
        var entry = await ApplyAsync(() => control.StopTimerAsync(cancellationToken));
        var tree = await TreeAsync(cancellationToken);

        audit.Record("stop_timer", McpCallKind.Action, entry is null ? "stop stopera: nie działał" : $"stop stopera: {PathOrBreak(entry, tree)}");
        return entry is null
            ? Serialize(new { Stopped = (object?)null, Message = "No timer was running." })
            : Serialize(new { Stopped = Entry(entry, tree, details: true) });
    }

    [McpServerTool(Name = "add_manual_entry", Title = "Add a manual entry", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Books a finished period of off-computer work on a topic. Times are local unless they carry an offset. Needs the actions switch. To book an away period reported by list_gaps, use assign_gap instead.")]
    public async Task<string> AddManualEntryAsync(
        [Description("Topic id from list_topics.")] long topic_id,
        [Description("Start, local time: YYYY-MM-DDTHH:MM.")] string start,
        [Description("End, local time: YYYY-MM-DDTHH:MM. Must be after the start, not in the future, at most 24 hours later.")] string end,
        [Description("Optional kind of activity, e.g. 'lutowanie', 'montaż', 'telefon'.")] string? activity = null,
        [Description("Optional note.")] string? note = null,
        CancellationToken cancellationToken = default)
    {
        await RequireAsync("add_manual_entry", McpCallKind.Action, cancellationToken);
        var startUtc = ParseMoment(start, "start");
        var endUtc = ParseMoment(end, "end");
        if (endUtc <= startUtc)
        {
            throw new McpException("'end' must be later than 'start'.");
        }

        if (endUtc - startUtc > TimeSpan.FromHours(24))
        {
            throw new McpException("An entry cannot be longer than 24 hours.");
        }

        if (endUtc > clock.UtcNow.AddMinutes(1))
        {
            throw new McpException($"'end' is in the future (it is {Local(clock.UtcNow)} now). For work that is still going on, use start_timer.");
        }

        var entry = await ApplyAsync(async () =>
        {
            await SignalLabeler.EnsureTopicAsync(topics, topic_id, cancellationToken);
            var created = await manual.CreateAsync(
                new ManualEntry
                {
                    TopicId = topic_id,
                    StartUtc = startUtc,
                    EndUtc = endUtc,
                    Activity = TopicForm.Blank(activity),
                    Note = TopicForm.Blank(note),
                    Origin = ManualEntryOrigin.Retro,
                },
                cancellationToken);
            await control.NotifyChangedAsync(AppChange.Data, cancellationToken);
            return created;
        });

        var tree = await TreeAsync(cancellationToken);
        audit.Record("add_manual_entry", McpCallKind.Action, $"wpis ręczny: {tree.PathOf(topic_id)}, {Span(startUtc, endUtc)}");
        return Serialize(new { Created = Entry(entry, tree, details: true) });
    }

    [McpServerTool(Name = "assign_gap", Title = "Book an away period", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Books an away period from list_gaps, or a part of it, on a topic, or marks it as a break. Give either topic_id or is_break. Needs the actions switch.")]
    public async Task<string> AssignGapAsync(
        [Description("Start of the period to book, as returned by list_gaps (or later, for a part of a gap).")] string start,
        [Description("End of the period to book, as returned by list_gaps (or earlier, for a part of a gap).")] string end,
        [Description("Topic id from list_topics. Leave out for a break.")] long? topic_id = null,
        [Description("True to mark the period as a break: nothing is billed and the gap is closed.")] bool is_break = false,
        [Description("Optional kind of activity.")] string? activity = null,
        [Description("Optional note.")] string? note = null,
        CancellationToken cancellationToken = default)
    {
        await RequireAsync("assign_gap", McpCallKind.Action, cancellationToken);
        if (is_break == (topic_id is not null))
        {
            throw new McpException("Give either 'topic_id' or 'is_break': true, not both and not neither.");
        }

        var startUtc = ParseMoment(start, "start");
        var endUtc = ParseMoment(end, "end");
        if (endUtc <= startUtc)
        {
            throw new McpException("'end' must be later than 'start'.");
        }

        // The period must lie inside one open gap; a minute of slack absorbs rounded times.
        var slack = TimeSpan.FromMinutes(1);
        var view = await gaps.GetAsync(Fmt.LocalDay(startUtc, Zone).AddDays(-1), Fmt.LocalDay(endUtc, Zone).AddDays(1), cancellationToken);
        var gap = view.Gaps.FirstOrDefault(g => g.StartUtc - slack <= startUtc && endUtc <= g.EndUtc + slack)
            ?? throw new McpException("That period is not inside an unassigned away period. Call list_gaps and use its start and end.");

        var entry = await ApplyAsync(() => gaps.AssignAsync(
            new GapAssignment(gap.StartUtc, gap.EndUtc, topic_id, startUtc, endUtc, activity, note ?? (is_break ? "Przerwa" : null)),
            cancellationToken));

        var tree = await TreeAsync(cancellationToken);
        audit.Record("assign_gap", McpCallKind.Action, $"luka {Span(entry.StartUtc, entry.EndUtc ?? endUtc)} → {PathOrBreak(entry, tree)}");
        return Serialize(new { Created = Entry(entry, tree, details: true) });
    }

    [McpServerTool(Name = "pin_topic", Title = "Mark a topic as waited on", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Pins a topic ('Czekam na to'): it keeps counting as a background thread while the user waits for it, until it is unpinned or the pin expires. Needs the actions switch.")]
    public async Task<string> PinTopicAsync(
        [Description("Topic id from list_topics.")] long topic_id,
        [Description("Optional note: what is being waited for.")] string? note = null,
        CancellationToken cancellationToken = default)
    {
        await RequireAsync("pin_topic", McpCallKind.Action, cancellationToken);
        var pin = await ApplyAsync(async () =>
        {
            await SignalLabeler.EnsureTopicAsync(topics, topic_id, cancellationToken);
            return await control.PinAsync(topic_id, TopicForm.Blank(note), cancellationToken);
        });

        var tree = await TreeAsync(cancellationToken);
        audit.Record("pin_topic", McpCallKind.Action, $"przypięcie: {tree.PathOf(topic_id)}");
        return Serialize(new { Pinned = new { pin.TopicId, Topic = tree.PathOf(pin.TopicId), Since = Local(pin.StartUtc) } });
    }

    [McpServerTool(Name = "unpin_topic", Title = "Stop waiting on a topic", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Ends the pin of a topic. Needs the actions switch.")]
    public async Task<string> UnpinTopicAsync(
        [Description("Topic id from list_topics.")] long topic_id,
        CancellationToken cancellationToken = default)
    {
        await RequireAsync("unpin_topic", McpCallKind.Action, cancellationToken);
        await ApplyAsync(async () =>
        {
            await control.UnpinAsync(topic_id, cancellationToken);
            return true;
        });

        var tree = await TreeAsync(cancellationToken);
        audit.Record("unpin_topic", McpCallKind.Action, $"odpięcie: {tree.PathOf(topic_id)}");
        return Serialize(new { Unpinned = new { TopicId = topic_id, Topic = tree.PathOf(topic_id) } });
    }

    // ---------------------------------------------------------------------------------------------------------
    // Helpers.
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>Refuses a details or action tool whose switch is off, and records the refusal.</summary>
    private async Task RequireAsync(string tool, McpCallKind kind, CancellationToken ct)
    {
        var permissions = await access.GetPermissionsAsync(ct);
        var allowed = kind switch
        {
            McpCallKind.Details => permissions.Details,
            McpCallKind.Action => permissions.Actions,
            _ => permissions.Enabled,
        };
        if (!allowed)
        {
            audit.Record(tool, kind, "odmowa: przełącznik wyłączony", allowed: false);
            throw new McpException(kind == McpCallKind.Details ? DetailsOff : ActionsOff);
        }
    }

    /// <summary>Runs a change; the services' own (Polish) validation messages go back to the assistant as the tool's error.</summary>
    private static async Task<T> ApplyAsync<T>(Func<Task<T>> change)
    {
        try
        {
            return await change();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw new McpException(ex.Message);
        }
    }

    private async Task<TopicTree> TreeAsync(CancellationToken ct) => new(await topics.GetAllAsync(ct));

    private object Entry(ManualEntry entry, TopicTree tree, bool details) => new
    {
        entry.Id,
        entry.TopicId,
        Topic = entry.TopicId is { } id ? tree.PathOf(id) : null,
        Break = entry.TopicId is null ? true : (bool?)null,
        Start = Local(entry.StartUtc),
        End = entry.EndUtc is { } end ? Local(end) : null,
        Running = entry.IsRunning ? true : (bool?)null,
        Minutes = entry.EndUtc is { } finished ? Minutes(finished - entry.StartUtc) : (int?)null,
        Origin = entry.Origin.ToString().ToLowerInvariant(),
        Activity = details ? entry.Activity : null,
        Note = details ? entry.Note : null,
    };

    private static string PathOrBreak(ManualEntry entry, TopicTree tree) => entry.TopicId is { } id ? tree.PathOf(id) : "przerwa";

    private DateOnly Today() => Fmt.LocalDay(clock.UtcNow, Zone);

    private (DateOnly From, DateOnly To) Range(string? from, string? to)
    {
        var first = ParseDay(from, "from") ?? Today();
        var last = ParseDay(to, "to") ?? first;
        CheckRange(first, last);
        return (first, last);
    }

    private static void CheckRange(DateOnly first, DateOnly last)
    {
        if (last < first)
        {
            throw new McpException("'to' is before 'from'.");
        }

        if (last.DayNumber - first.DayNumber >= MaxReportDays)
        {
            throw new McpException($"The range is too long; ask for at most {MaxReportDays} days at a time.");
        }
    }

    private static DateOnly? ParseDay(string? text, string name)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : throw new McpException($"'{name}' must be a date in the form YYYY-MM-DD.");
    }

    private DateTimeOffset ParseMoment(string? text, string name)
    {
        var value = text?.Trim() ?? "";
        if (DateTimeOffset.TryParseExact(value, MomentFormatsWithOffset, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var exact))
        {
            return exact.ToUniversalTime();
        }

        if (DateTime.TryParseExact(value, MomentFormatsLocal, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            return Fmt.LocalToUtc(local, Zone);
        }

        throw new McpException($"'{name}' must be a local date and time in the form YYYY-MM-DDTHH:MM.");
    }

    private static AllocationMode? ParseMode(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "weighted" => AllocationMode.Weighted,
        "equal" => AllocationMode.Equal,
        "full" => AllocationMode.Full,
        "foreground_only" or "foreground" => AllocationMode.ForegroundOnly,
        _ => throw new McpException("'mode' must be one of: weighted, equal, full, foreground_only."),
    };

    private static string ModeName(AllocationMode mode) => JsonNamingPolicy.SnakeCaseLower.ConvertName(mode.ToString());

    private string Local(DateTimeOffset utc) => Fmt.ToLocal(utc, Zone).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    private string Span(DateTimeOffset startUtc, DateTimeOffset endUtc) =>
        $"{Fmt.ToLocal(startUtc, Zone).ToString("dd.MM HH:mm", Fmt.Pl)}–{Fmt.ToLocal(endUtc, Zone).ToString("HH:mm", Fmt.Pl)}";

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Period(DateOnly first, DateOnly last) =>
        first == last ? first.ToString("dd.MM.yyyy", Fmt.Pl) : $"{first.ToString("dd.MM", Fmt.Pl)}–{last.ToString("dd.MM.yyyy", Fmt.Pl)}";

    private static double Hours(TimeSpan time) => Math.Round(time.TotalHours, 2);

    private static int Minutes(TimeSpan time) => (int)Math.Round(time.TotalMinutes, MidpointRounding.AwayFromZero);

    private static string Serialize(object value) => JsonSerializer.Serialize(value, Json);
}

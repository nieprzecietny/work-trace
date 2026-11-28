using WorkTrace.App.Reports;
using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Workbench;

public enum SliceKind
{
    Foreground = 1,
    Background = 2,
    Manual = 3,
}

/// <param name="Share">Share in the chosen mode (time-weighted average for merged slices).</param>
/// <param name="LeftPct">Position inside the timeline, 0..100.</param>
public sealed record TimelineSegment(
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    SliceKind Kind,
    double Share,
    double LeftPct,
    double WidthPct,
    string Tooltip);

/// <param name="IsRest">The "pozostałe" lane that folds every thread below the top ones.</param>
/// <param name="Total">Time of the lane in the chosen mode.</param>
public sealed record TimelineLane(
    string Label,
    AllocationBucket? Bucket,
    long? TopicId,
    bool IsRest,
    TimeSpan Total,
    IReadOnlyList<TimelineSegment> Segments);

/// <summary>A session-state period or a gap drawn as a band over the timeline.</summary>
/// <param name="Kind">"active", "idle", "locked", "suspended", "paused" or "gap" (used as a CSS class suffix).</param>
public sealed record TimelineBand(DateTimeOffset StartUtc, DateTimeOffset EndUtc, string Kind, double LeftPct, double WidthPct, string Tooltip);

public sealed record TimelineTick(double LeftPct, string Label);

/// <param name="StartUtc">Start of the drawn working range (whole local hours).</param>
public sealed record TimelineView(
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    IReadOnlyList<TimelineLane> Lanes,
    IReadOnlyList<TimelineBand> States,
    IReadOnlyList<TimelineBand> Gaps,
    IReadOnlyList<TimelineTick> Ticks);

/// <param name="Path">Full topic path, or the bucket name.</param>
/// <param name="Foreground">Wall-clock time as the foreground thread (ForegroundOnly share).</param>
public sealed record DayTotalRow(AllocationBucket Bucket, long? TopicId, string Path, TimeSpan Duration, TimeSpan Foreground, TimeSpan Manual);

/// <param name="State">Current session state; null when the tracker has not reported recently.</param>
public sealed record NowView(
    SessionState? State,
    IReadOnlyList<string> Foreground,
    IReadOnlyList<string> Background,
    IReadOnlyList<string> Pins,
    ManualEntry? Timer,
    string? TimerTopic);

/// <param name="Topic">Topic path or a Polish disposition ("nieprzypisany", "do oznaczenia" …).</param>
/// <param name="CanAssign">Unassigned Business signal: inline assignment is offered.</param>
public sealed record DaySignalRow(long SignalId, string Name, SignalSource Source, TimeSpan Focused, TimeSpan Present, string Topic, bool CanAssign);

public sealed record TodayView(
    DateOnly Day,
    AllocationMode Mode,
    bool IsToday,
    IReadOnlyList<DayTotalRow> Topics,
    IReadOnlyList<DayTotalRow> Others,
    DayTotalRow Sum,
    TimelineView Timeline,
    NowView? Now,
    IReadOnlyList<DaySignalRow> Signals);

/// <summary>Everything the Dziś page shows for one local day.</summary>
public interface ITodayService
{
    TimeZoneInfo Zone { get; }

    DateOnly Today { get; }

    Task<AllocationMode> GetDefaultModeAsync(CancellationToken ct = default);

    Task<TodayView> GetAsync(DateOnly day, AllocationMode mode, CancellationToken ct = default);

    /// <summary>Inline assignment from "Sygnały dnia" (label + refresh + notify).</summary>
    Task AssignAsync(long signalId, long topicId, string? note, CancellationToken ct = default);
}

public sealed class TodayService(
    IReportService reports,
    IAllocationEngine engine,
    IAllocationSummarizer summarizer,
    ITrackingStore tracking,
    ITopicStore topics,
    IAssignmentStore assignments,
    ISettingsStore settings,
    ISignalLabeler labeler,
    IAppControl control,
    IClock clock) : ITodayService
{
    public const int MaxLanes = 8;
    public const int MaxSignals = 30;
    public const string RestLabel = "pozostałe";

    public TimeZoneInfo Zone => reports.Zone;

    public DateOnly Today => Fmt.LocalDay(clock.UtcNow, Zone);

    public async Task<AllocationMode> GetDefaultModeAsync(CancellationToken ct = default) => (await settings.GetAsync(ct)).DefaultMode;

    public Task AssignAsync(long signalId, long topicId, string? note, CancellationToken ct = default) =>
        labeler.LabelAsync(signalId, topicId, note, ct);

    public async Task<TodayView> GetAsync(DateOnly day, AllocationMode mode, CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var (fromUtc, toUtc) = reports.RangeOf(day, day);
        var input = await reports.LoadInputAsync(fromUtc, toUtc, ct);
        var result = engine.Allocate(input);
        var tree = new TopicTree(await topics.GetAllAsync(ct));
        var isToday = day == Fmt.LocalDay(now, Zone);

        var (topicRows, otherRows, sum) = Totals(result, mode, day, tree);
        var timeline = BuildTimeline(result, input.SessionStates, fromUtc, toUtc, mode, tree, Zone);
        var nowView = isToday ? BuildNow(result, input.SessionStates, input.Settings, now, tree) : null;
        var signals = await DaySignalsAsync(fromUtc, toUtc, tree, ct);

        return new TodayView(day, mode, isToday, topicRows, otherRows, sum, timeline, nowView, signals);
    }

    /// <summary>The summarizer's totals for <paramref name="day"/> (no rounding), topics by path, then the other buckets, then the sum.</summary>
    internal (List<DayTotalRow> Topics, List<DayTotalRow> Others, DayTotalRow Sum) Totals(
        AllocationResult result, AllocationMode mode, DateOnly day, TopicTree tree)
    {
        var totals = summarizer.Summarize(result, mode, Zone, RoundingRule.None).Where(t => t.Day == day).ToList();
        var topicsRows = totals
            .Where(t => t.Bucket == AllocationBucket.Topic && t.TopicId is not null)
            .GroupBy(t => t.TopicId!.Value)
            .Select(g => new DayTotalRow(AllocationBucket.Topic, g.Key, tree.PathOf(g.Key),
                Sum(g.Select(t => t.Duration)), Sum(g.Select(t => t.ForegroundDuration)), Sum(g.Select(t => t.ManualDuration))))
            .Where(r => r.Duration > TimeSpan.Zero || r.Foreground > TimeSpan.Zero)
            .OrderBy(r => r.Path, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var others = new[] { AllocationBucket.Unassigned, AllocationBucket.Private, AllocationBucket.Ignored }
            .Select(b =>
            {
                var rows = totals.Where(t => t.Bucket == b).ToList();
                return new DayTotalRow(b, null, Fmt.Bucket(b),
                    Sum(rows.Select(t => t.Duration)), Sum(rows.Select(t => t.ForegroundDuration)), Sum(rows.Select(t => t.ManualDuration)));
            })
            .ToList();
        var all = topicsRows.Concat(others).ToList();
        var sum = new DayTotalRow(AllocationBucket.Topic, null, "Razem",
            Sum(all.Select(r => r.Duration)), Sum(all.Select(r => r.Foreground)), Sum(all.Select(r => r.Manual)));
        return (topicsRows, others, sum);
    }

    /// <summary>Lanes, session states, gaps and hour ticks over the day's working range.</summary>
    public static TimelineView BuildTimeline(
        AllocationResult result,
        IReadOnlyList<SessionStateSpan> states,
        DateTimeOffset dayFromUtc,
        DateTimeOffset dayToUtc,
        AllocationMode mode,
        TopicTree tree,
        TimeZoneInfo zone)
    {
        var (start, end) = WorkingRange(result, states, dayFromUtc, dayToUtc, zone);
        var total = (end - start).TotalMilliseconds;
        double Pos(DateTimeOffset t) => Math.Clamp((t - start).TotalMilliseconds / total * 100, 0, 100);

        var byThread = result.Slices
            .Where(s => s.EndUtc > start && s.StartUtc < end)
            .GroupBy(s => (s.Bucket, s.TopicId))
            .Select(g => (Key: g.Key, Slices: g.OrderBy(s => s.StartUtc).ToList(),
                Time: Sum(g.Select(s => s.DurationFor(mode))), Wall: Sum(g.Select(s => s.Length))))
            .OrderByDescending(x => x.Time)
            .ThenByDescending(x => x.Wall)
            .ThenBy(x => x.Key.Bucket)
            .ThenBy(x => x.Key.TopicId)
            .ToList();

        var lanes = new List<TimelineLane>();
        var keep = byThread.Count > MaxLanes ? MaxLanes - 1 : byThread.Count;
        foreach (var thread in byThread.Take(keep))
        {
            var label = WorkbenchText.Thread(tree, thread.Key.Bucket, thread.Key.TopicId);
            lanes.Add(new TimelineLane(label, thread.Key.Bucket, thread.Key.TopicId, false, thread.Time,
                Segments(thread.Slices, mode, label, exact: true)));
        }

        if (byThread.Count > keep)
        {
            var rest = byThread.Skip(keep).ToList();
            var slices = rest.SelectMany(r => r.Slices).OrderBy(s => s.StartUtc).ToList();
            lanes.Add(new TimelineLane($"{RestLabel} ({rest.Count})", null, null, true, Sum(rest.Select(r => r.Time)),
                Segments(slices, mode, RestLabel, exact: false)));
        }

        var stateBands = states
            .Where(s => s.EndUtc > start && s.StartUtc < end)
            .OrderBy(s => s.StartUtc)
            .Select(s =>
            {
                var a = s.StartUtc < start ? start : s.StartUtc;
                var b = s.EndUtc > end ? end : s.EndUtc;
                return new TimelineBand(a, b, StateKind(s.State), Pos(a), Pos(b) - Pos(a),
                    $"{Fmt.Time(a, zone)}–{Fmt.Time(b, zone)} ({Fmt.Duration(b - a)}): {WorkbenchText.State(s.State)}");
            })
            .ToList();

        var gapBands = result.Gaps
            .Where(g => g.EndUtc > start && g.StartUtc < end)
            .Select(g => new TimelineBand(g.StartUtc, g.EndUtc, "gap", Pos(g.StartUtc), Pos(g.EndUtc) - Pos(g.StartUtc),
                $"Luka {Fmt.Time(g.StartUtc, zone)}–{Fmt.Time(g.EndUtc, zone)} ({Fmt.Duration(g.EndUtc - g.StartUtc)}): {WorkbenchText.Reason(g.Reason)}"))
            .ToList();

        var ticks = new List<TimelineTick>();
        var hours = (end - start).TotalHours;
        var step = hours > 12 ? 2 : 1;
        for (var t = start; t <= end; t = t.AddHours(step))
        {
            ticks.Add(new TimelineTick(Pos(t), Fmt.Time(t, zone)));
        }

        return new TimelineView(start, end, lanes, stateBands, gapBands, ticks);

        List<TimelineSegment> Segments(List<AllocationSlice> slices, AllocationMode m, string label, bool exact)
        {
            var merged = new List<(DateTimeOffset Start, DateTimeOffset End, SliceKind Kind, double ShareMs)>();
            foreach (var s in slices)
            {
                var a = s.StartUtc < start ? start : s.StartUtc;
                var b = s.EndUtc > end ? end : s.EndUtc;
                if (b <= a)
                {
                    continue;
                }

                var kind = s.IsManual ? SliceKind.Manual : s.IsForeground ? SliceKind.Foreground : SliceKind.Background;
                var shareMs = s.ShareFor(m) * (b - a).TotalMilliseconds;
                if (merged.Count > 0)
                {
                    var last = merged[^1];
                    var lastShare = last.ShareMs / Math.Max(1, (last.End - last.Start).TotalMilliseconds);
                    if (last.Kind == kind && last.End >= a && (!exact || Math.Abs(lastShare - s.ShareFor(m)) < 0.001))
                    {
                        merged[^1] = (last.Start, b > last.End ? b : last.End, kind, last.ShareMs + shareMs);
                        continue;
                    }
                }

                merged.Add((a, b, kind, shareMs));
            }

            return merged.Select(x =>
            {
                var share = x.ShareMs / Math.Max(1, (x.End - x.Start).TotalMilliseconds);
                var what = x.Kind switch
                {
                    SliceKind.Manual => "wpis ręczny",
                    SliceKind.Foreground => "pierwszy plan",
                    _ => "w tle",
                };
                var tooltip = $"{label}: {Fmt.Time(x.Start, zone)}–{Fmt.Time(x.End, zone)} ({Fmt.Duration(x.End - x.Start)}), {what}, udział {WorkbenchText.Percent(share)}";
                return new TimelineSegment(x.Start, x.End, x.Kind, share, Pos(x.Start), Pos(x.End) - Pos(x.Start), tooltip);
            }).ToList();
        }
    }

    /// <summary>Whole local hours around everything that happened in the day; 08:00–16:00 for an empty day.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End) WorkingRange(
        AllocationResult result, IReadOnlyList<SessionStateSpan> states, DateTimeOffset dayFromUtc, DateTimeOffset dayToUtc, TimeZoneInfo zone)
    {
        var times = result.Slices.SelectMany(s => new[] { s.StartUtc, s.EndUtc })
            .Concat(result.Gaps.SelectMany(g => new[] { g.StartUtc, g.EndUtc }))
            .Concat(states.Where(s => s.EndUtc > dayFromUtc && s.StartUtc < dayToUtc).SelectMany(s => new[] { s.StartUtc, s.EndUtc }))
            .Select(t => t < dayFromUtc ? dayFromUtc : t > dayToUtc ? dayToUtc : t)
            .ToList();

        var day = DateOnly.FromDateTime(Fmt.ToLocal(dayFromUtc, zone).DateTime);
        if (times.Count == 0)
        {
            return (Fmt.LocalToUtc(day.ToDateTime(new TimeOnly(8, 0)), zone), Fmt.LocalToUtc(day.ToDateTime(new TimeOnly(16, 0)), zone));
        }

        var first = Fmt.ToLocal(times.Min(), zone).DateTime;
        var last = Fmt.ToLocal(times.Max(), zone).DateTime;
        var startLocal = new DateTime(first.Year, first.Month, first.Day, first.Hour, 0, 0, DateTimeKind.Unspecified);
        var endLocal = new DateTime(last.Year, last.Month, last.Day, last.Hour, 0, 0, DateTimeKind.Unspecified);
        if (endLocal < last || endLocal == startLocal)
        {
            endLocal = endLocal.AddHours(1);
        }

        var start = Fmt.LocalToUtc(startLocal, zone);
        var end = Fmt.LocalToUtc(endLocal, zone);
        start = start < dayFromUtc ? dayFromUtc : start;
        end = end > dayToUtc ? dayToUtc : end;
        return end > start ? (start, end) : (dayFromUtc, dayToUtc);
    }

    /// <summary>The "Teraz" strip: state, threads of the latest elementary interval, pins and the running timer.</summary>
    internal NowView BuildNow(AllocationResult result, IReadOnlyList<SessionStateSpan> states, TrackerSettings current, DateTimeOffset now, TopicTree tree)
    {
        var fresh = TimeSpan.FromSeconds(Math.Max(60, current.MaxSnapshotGapSeconds * 2));
        var status = control.Status;

        SessionState? state = null;
        if (status.IsPaused)
        {
            state = SessionState.Paused;
        }
        else if (states.Where(s => s.EndUtc >= now - fresh && s.StartUtc <= now).MaxBy(s => s.EndUtc) is { } latest)
        {
            state = latest.State;
        }

        var foreground = new List<string>();
        var background = new List<string>();
        if (result.Slices.Count > 0)
        {
            var lastEnd = result.Slices.Max(s => s.EndUtc);
            if (lastEnd >= now - fresh)
            {
                foreach (var s in result.Slices.Where(s => s.StartUtc < lastEnd && s.EndUtc >= lastEnd).OrderByDescending(s => s.WeightedShare))
                {
                    var label = WorkbenchText.Thread(tree, s.Bucket, s.TopicId) + (s.IsManual ? " (ręcznie)" : "");
                    (s.IsForeground ? foreground : background).Add(label);
                }
            }
        }

        var pins = status.ActivePins.Select(p => tree.PathOf(p.TopicId)).ToList();
        var timer = status.RunningTimer;
        return new NowView(state, foreground, background, pins, timer,
            timer is null ? null : timer.TopicId is { } t ? tree.PathOf(t) : "(bez tematu)");
    }

    private async Task<List<DaySignalRow>> DaySignalsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, TopicTree tree, CancellationToken ct)
    {
        var usage = (await tracking.GetUsageAsync(fromUtc, toUtc, ct))
            .Where(u => u.Focused > TimeSpan.Zero)
            .OrderByDescending(u => u.Focused)
            .ThenByDescending(u => u.Present)
            .ToList();
        if (usage.Count == 0)
        {
            return [];
        }

        var signals = (await tracking.GetSignalsAsync(usage.Select(u => u.SignalId).ToList(), ct)).ToDictionary(s => s.Id);
        var resolved = (await assignments.GetAllAsync(ct)).Where(a => !a.IsScoped).GroupBy(a => a.SignalId).ToDictionary(g => g.Key, g => g.Last());
        var rows = new List<DaySignalRow>();
        foreach (var u in usage)
        {
            if (!signals.TryGetValue(u.SignalId, out var s) || SignalSpecificity.IsContextOnly(s.Source))
            {
                continue;
            }

            var a = resolved.GetValueOrDefault(s.Id);
            var placeholder = s.Identity.IsPlaceholder || s.Privacy == PrivacyClass.Private;
            string topic;
            if (placeholder)
            {
                topic = s.Privacy == PrivacyClass.Private ? "prywatne" : "wygasłe";
            }
            else if (s.Privacy == PrivacyClass.Ignored)
            {
                topic = "ignorowany";
            }
            else if (a is { Disposition: Disposition.Topic, TopicId: { } tid })
            {
                topic = tree.PathOf(tid);
            }
            else
            {
                topic = s.Privacy == PrivacyClass.Unknown ? "do oznaczenia" : "nieprzypisany";
            }

            var canAssign = !placeholder && s.Privacy == PrivacyClass.Business
                && (a is null || a.Disposition == Disposition.Unassigned);
            rows.Add(new DaySignalRow(s.Id, WorkbenchText.SignalName(s), s.Source, u.Focused, u.Present, topic, canAssign));
            if (rows.Count >= MaxSignals)
            {
                break;
            }
        }

        return rows;
    }

    private static string StateKind(SessionState state) => state switch
    {
        SessionState.Active => "active",
        SessionState.Idle => "idle",
        SessionState.Locked => "locked",
        SessionState.Suspended => "suspended",
        _ => "paused",
    };

    private static TimeSpan Sum(IEnumerable<TimeSpan> values) => values.Aggregate(TimeSpan.Zero, (a, b) => a + b);
}

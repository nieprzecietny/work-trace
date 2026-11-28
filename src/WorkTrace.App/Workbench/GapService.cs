using WorkTrace.App.Reports;
using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Workbench;

/// <param name="ContinueTopicId">Topic that was in the computer foreground right before the gap, if any.</param>
public sealed record GapRow(
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    GapReason Reason,
    long? ContinueTopicId,
    string? ContinueTopicPath)
{
    public TimeSpan Duration => EndUtc - StartUtc;
}

/// <param name="EntryTopicPath">Topic of the manual entry, or "(przerwa)".</param>
public sealed record OverlapRow(long ManualEntryId, string EntryTopicPath, DateTimeOffset StartUtc, DateTimeOffset EndUtc)
{
    public TimeSpan Duration => EndUtc - StartUtc;
}

public sealed record GapsView(
    DateOnly From,
    DateOnly To,
    IReadOnlyList<GapRow> Gaps,
    IReadOnlyList<OverlapRow> Overlaps,
    IReadOnlyList<Topic> RecentTopics);

/// <summary>What to do with (part of) a gap. <see cref="TopicId"/> null records a break.</summary>
/// <param name="FromUtc">Start of the part to assign; clipped to the gap.</param>
/// <param name="ToUtc">End of the part to assign; clipped to the gap.</param>
public sealed record GapAssignment(
    DateTimeOffset GapStartUtc,
    DateTimeOffset GapEndUtc,
    long? TopicId,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? Activity = null,
    string? Note = null);

/// <summary>Unassigned away time (Luki) and manual-entry overlaps.</summary>
public interface IGapService
{
    TimeZoneInfo Zone { get; }

    /// <summary>Gaps and overlaps of the local days [from, to], oldest first, plus up to five recent manual topics.</summary>
    Task<GapsView> GetAsync(DateOnly from, DateOnly to, CancellationToken ct = default);

    /// <summary>Open gaps of the last <paramref name="days"/> local days including today (navigation counter).</summary>
    Task<int> CountRecentAsync(int days = 7, CancellationToken ct = default);

    /// <summary>Creates a manual entry with origin Gap for the chosen part of the gap and notifies.</summary>
    /// <exception cref="InvalidOperationException">Polish message for an empty range or an archived topic.</exception>
    Task<ManualEntry> AssignAsync(GapAssignment assignment, CancellationToken ct = default);

    /// <summary>
    /// Resolves the local "HH:mm" / "HH:mm:ss" inputs of the "Inny temat…" form against a gap. A time earlier
    /// than the gap's start is read as the next day (gaps that cross midnight). An input that still shows the
    /// gap's own rounded bound keeps the exact bound. Returns a Polish error or null.
    /// </summary>
    string? ResolveRange(GapRow gap, string? fromText, string? toText, out DateTimeOffset fromUtc, out DateTimeOffset toUtc);

    /// <summary>"HH:mm" of <paramref name="utc"/> in <see cref="Zone"/>, the value of a time input.</summary>
    string InputValue(DateTimeOffset utc);
}

public sealed class GapService(
    IReportService reports,
    IManualEntryStore manual,
    ITopicStore topics,
    IAppControl control,
    IClock clock) : IGapService
{
    /// <summary>How far back before a gap the last foreground slice may end and still count as "right before".</summary>
    public static readonly TimeSpan ContinueLookback = TimeSpan.FromMinutes(5);

    public const int RecentTopicCount = 5;

    public TimeZoneInfo Zone => reports.Zone;

    public async Task<GapsView> GetAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (to < from)
        {
            (from, to) = (to, from);
        }

        var (fromUtc, toUtc) = reports.RangeOf(from, to);
        var result = await reports.AllocateAsync(fromUtc, toUtc, ct);
        var tree = new TopicTree(await topics.GetAllAsync(ct));

        var gaps = result.Gaps
            .OrderBy(g => g.StartUtc)
            .Select(g =>
            {
                var cont = ContinueTopic(result.Slices, g);
                return new GapRow(g.StartUtc, g.EndUtc, g.Reason, cont, cont is null ? null : tree.PathOf(cont));
            })
            .ToList();

        var entries = result.Overlaps.Count == 0
            ? new Dictionary<long, ManualEntry>()
            : (await manual.GetAsync(fromUtc - TimeSpan.FromDays(1), toUtc, ct)).ToDictionary(e => e.Id);
        var overlaps = result.Overlaps
            .OrderBy(o => o.StartUtc)
            .Select(o => new OverlapRow(
                o.ManualEntryId,
                entries.TryGetValue(o.ManualEntryId, out var e) && e.TopicId is { } t ? tree.PathOf(t) : "(przerwa)",
                o.StartUtc,
                o.EndUtc))
            .ToList();

        var recent = await control.GetRecentTopicsAsync(RecentTopicCount, ct);
        return new GapsView(from, to, gaps, overlaps, recent);
    }

    public async Task<int> CountRecentAsync(int days = 7, CancellationToken ct = default)
    {
        var today = Fmt.LocalDay(clock.UtcNow, Zone);
        var (fromUtc, toUtc) = reports.RangeOf(today.AddDays(-(Math.Max(1, days) - 1)), today);
        return (await reports.AllocateAsync(fromUtc, toUtc, ct)).Gaps.Count;
    }

    public async Task<ManualEntry> AssignAsync(GapAssignment a, CancellationToken ct = default)
    {
        var start = Max(a.FromUtc ?? a.GapStartUtc, a.GapStartUtc);
        var end = Min(a.ToUtc ?? a.GapEndUtc, a.GapEndUtc);
        if (end <= start)
        {
            throw new InvalidOperationException("Wybrany zakres jest pusty albo leży poza luką.");
        }

        if (a.TopicId is { } topicId)
        {
            await SignalLabeler.EnsureTopicAsync(topics, topicId, ct);
        }

        var entry = await manual.CreateAsync(new ManualEntry
        {
            TopicId = a.TopicId,
            StartUtc = start,
            EndUtc = end,
            Activity = TopicForm.Blank(a.Activity),
            Note = TopicForm.Blank(a.Note),
            Origin = ManualEntryOrigin.Gap,
        }, ct);
        await control.NotifyChangedAsync(AppChange.Data, ct);
        return entry;
    }

    public string? ResolveRange(GapRow gap, string? fromText, string? toText, out DateTimeOffset fromUtc, out DateTimeOffset toUtc)
    {
        fromUtc = gap.StartUtc;
        toUtc = gap.EndUtc;
        if (!TimeText.TryParse(fromText, out var from))
        {
            return "Nieprawidłowa godzina początku.";
        }

        if (!TimeText.TryParse(toText, out var to))
        {
            return "Nieprawidłowa godzina końca.";
        }

        fromUtc = Resolve(gap, from, gap.StartUtc);
        toUtc = Resolve(gap, to, gap.EndUtc);
        if (fromUtc < gap.StartUtc)
        {
            fromUtc = gap.StartUtc;
        }

        if (toUtc > gap.EndUtc)
        {
            toUtc = gap.EndUtc;
        }

        return toUtc <= fromUtc ? "Koniec musi być później niż początek i oba muszą leżeć w luce." : null;
    }

    /// <summary>Local wall-clock time of <paramref name="utc"/> as the form shows it.</summary>
    public string InputValue(DateTimeOffset utc) => TimeText.Format(TimeOnly.FromDateTime(Fmt.ToLocal(utc, Zone).DateTime));

    /// <summary>
    /// The topic thread that was the computer foreground (not a manual entry) in the last foreground slice ending
    /// at most <see cref="ContinueLookback"/> before the gap; null when that slice was not a topic.
    /// </summary>
    public static long? ContinueTopic(IReadOnlyList<AllocationSlice> slices, GapSlice gap)
    {
        AllocationSlice? last = null;
        foreach (var s in slices)
        {
            if (!s.IsForeground || s.IsManual || s.EndUtc > gap.StartUtc || s.EndUtc < gap.StartUtc - ContinueLookback)
            {
                continue;
            }

            if (last is null || s.EndUtc > last.EndUtc)
            {
                last = s;
            }
        }

        return last is { Bucket: AllocationBucket.Topic } ? last.TopicId : null;
    }

    private DateTimeOffset Resolve(GapRow gap, TimeOnly time, DateTimeOffset exactBound)
    {
        if (InputValue(exactBound) == TimeText.Format(time))
        {
            return exactBound;
        }

        var startLocal = Fmt.ToLocal(gap.StartUtc, Zone);
        var day = DateOnly.FromDateTime(startLocal.DateTime);
        var candidate = Fmt.LocalToUtc(day.ToDateTime(time), Zone);
        if (candidate < gap.StartUtc - TimeSpan.FromMinutes(1))
        {
            candidate = Fmt.LocalToUtc(day.AddDays(1).ToDateTime(time), Zone);
        }

        return candidate;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}

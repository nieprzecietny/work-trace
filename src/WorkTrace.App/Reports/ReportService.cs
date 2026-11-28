using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Reports;

public sealed class ReportService(
    ITrackingStore tracking,
    ITopicStore topics,
    IAssignmentStore assignments,
    IPinStore pins,
    IManualEntryStore manual,
    ISettingsStore settings,
    IAllocationEngine engine,
    IAllocationSummarizer summarizer,
    IClock clock,
    TimeZoneInfo? zone = null) : IReportService
{
    private static readonly AllocationBucket[] OtherBuckets =
        [AllocationBucket.Unassigned, AllocationBucket.Private, AllocationBucket.Ignored];

    public TimeZoneInfo Zone { get; } = zone ?? TimeZoneInfo.Local;

    public (DateTimeOffset FromUtc, DateTimeOffset ToUtc) RangeOf(DateOnly from, DateOnly to)
    {
        if (to < from)
        {
            (from, to) = (to, from);
        }

        return (Fmt.StartOfDayUtc(from, Zone), Fmt.StartOfDayUtc(to.AddDays(1), Zone));
    }

    public async Task<AllocationInput> LoadInputAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        var currentSettings = await settings.GetAsync(ct);
        var allTopics = await topics.GetAllAsync(ct);
        var loadFrom = fromUtc - AllocationInput.Lookback(currentSettings, allTopics);

        var spans = await tracking.GetSpansAsync(loadFrom, toUtc, ct);
        var states = await tracking.GetSessionStatesAsync(loadFrom, toUtc, ct);
        var signalIds = spans.Select(s => s.SignalId).Distinct().ToArray();
        IReadOnlyList<Signal> signals = signalIds.Length == 0 ? [] : await tracking.GetSignalsAsync(signalIds, ct);
        var allAssignments = await assignments.GetAllAsync(ct);
        var signalSet = signalIds.ToHashSet();

        return new AllocationInput
        {
            FromUtc = fromUtc,
            ToUtc = toUtc,
            NowUtc = clock.UtcNow,
            Settings = currentSettings,
            Spans = spans,
            SessionStates = states,
            SignalSources = signals.ToDictionary(s => s.Id, s => s.Source),
            Assignments = [.. allAssignments.Where(a => signalSet.Contains(a.SignalId))],
            Topics = allTopics,
            Pins = await pins.GetAsync(loadFrom, toUtc, ct),
            ManualEntries = await manual.GetAsync(loadFrom, toUtc, ct),
        };
    }

    public async Task<AllocationResult> AllocateAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
        engine.Allocate(await LoadInputAsync(fromUtc, toUtc, ct));

    public async Task<Report> BuildAsync(ReportRequest request, CancellationToken ct = default)
    {
        var from = request.From <= request.To ? request.From : request.To;
        var to = request.From <= request.To ? request.To : request.From;
        var (fromUtc, toUtc) = RangeOf(from, to);
        var result = await AllocateAsync(fromUtc, toUtc, ct);
        var totals = summarizer.Summarize(result, request.Mode, Zone, request.Rounding);
        var tree = new TopicTree(await topics.GetAllAsync(ct));

        var days = new List<DateOnly>();
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            days.Add(d);
        }

        var dayIndex = days.Select((d, i) => (d, i)).ToDictionary(x => x.d, x => x.i);

        // Own time per topic per day, and per other bucket per day.
        var own = new Dictionary<long, TimeSpan[]>();
        var ownManual = new Dictionary<long, TimeSpan>();
        var other = OtherBuckets.ToDictionary(b => b, _ => new TimeSpan[days.Count]);
        var otherManual = OtherBuckets.ToDictionary(b => b, _ => TimeSpan.Zero);
        foreach (var total in totals)
        {
            if (!dayIndex.TryGetValue(total.Day, out var i))
            {
                continue;
            }

            if (total.Bucket == AllocationBucket.Topic && total.TopicId is { } id)
            {
                if (!own.TryGetValue(id, out var arr))
                {
                    own[id] = arr = new TimeSpan[days.Count];
                }

                arr[i] += total.Duration;
                ownManual[id] = ownManual.GetValueOrDefault(id) + total.ManualDuration;
            }
            else if (other.TryGetValue(total.Bucket, out var arr))
            {
                arr[i] += total.Duration;
                otherManual[total.Bucket] += total.ManualDuration;
            }
        }

        // Roll own time up the tree. Topics unknown to the tree (deleted) become roots named by id.
        var subtree = new Dictionary<long, TimeSpan[]>();
        var subtreeManual = new Dictionary<long, TimeSpan>();
        var orphans = new List<long>();
        foreach (var (id, arr) in own)
        {
            var chain = tree.Find(id) is null ? [id] : tree.SelfAndAncestors(id).ToList();
            if (tree.Find(id) is null)
            {
                orphans.Add(id);
            }

            foreach (var node in chain)
            {
                if (!subtree.TryGetValue(node, out var acc))
                {
                    subtree[node] = acc = new TimeSpan[days.Count];
                }

                for (var i = 0; i < arr.Length; i++)
                {
                    acc[i] += arr[i];
                }

                subtreeManual[node] = subtreeManual.GetValueOrDefault(node) + ownManual.GetValueOrDefault(id);
            }
        }

        var rows = new List<ReportRow>();
        var dayTotals = new TimeSpan[days.Count];
        var billable = TimeSpan.Zero;
        foreach (var (topic, depth) in tree.Flatten(t => subtree.ContainsKey(t.Id)))
        {
            var arr = subtree[topic.Id];
            var ownTotal = own.TryGetValue(topic.Id, out var ownArr) ? Sum(ownArr) : TimeSpan.Zero;
            var effectiveBillable = tree.SelfAndAncestors(topic.Id).All(a => tree.Find(a)!.Billable);
            if (effectiveBillable)
            {
                billable += ownTotal;
            }

            if (depth == 0)
            {
                for (var i = 0; i < arr.Length; i++)
                {
                    dayTotals[i] += arr[i];
                }
            }

            rows.Add(new ReportRow(
                AllocationBucket.Topic, topic.Id, topic.Name, tree.PathOf(topic.Id), topic.Code, depth,
                tree.ChildrenOf(topic.Id).Any(c => subtree.ContainsKey(c.Id)), effectiveBillable, topic.Color,
                arr, Sum(arr), ownTotal, subtreeManual.GetValueOrDefault(topic.Id)));
        }

        foreach (var id in orphans)
        {
            var arr = subtree[id];
            for (var i = 0; i < arr.Length; i++)
            {
                dayTotals[i] += arr[i];
            }

            var name = $"(usunięty temat {id})";
            rows.Add(new ReportRow(AllocationBucket.Topic, id, name, name, null, 0, false, false, null,
                arr, Sum(arr), Sum(arr), subtreeManual.GetValueOrDefault(id)));
        }

        var otherRows = OtherBuckets
            .Select(b => new ReportRow(b, null, Fmt.Bucket(b), Fmt.Bucket(b), null, 0, false, false, null,
                other[b], Sum(other[b]), Sum(other[b]), otherManual[b]))
            .ToList();

        return new Report(
            request with { From = from, To = to },
            fromUtc,
            toUtc,
            days,
            rows,
            otherRows,
            dayTotals,
            Sum(dayTotals),
            billable,
            totals);
    }

    private static TimeSpan Sum(IEnumerable<TimeSpan> values) => values.Aggregate(TimeSpan.Zero, (a, b) => a + b);
}

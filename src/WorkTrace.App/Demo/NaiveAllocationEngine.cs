using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Demo;

/// <summary>
/// Demo stand-in for the real allocation engine: manual entries first, otherwise the computer foreground in
/// state Active. No background threads, pins, decay, gaps or overlaps. Every active thread gets an equal share
/// in all modes except Full. Replaced by the real engine in the integration phase.
/// </summary>
public sealed class NaiveAllocationEngine : IAllocationEngine
{
    public AllocationResult Allocate(AllocationInput input)
    {
        var from = input.FromUtc;
        var to = input.ToUtc;
        if (to <= from)
        {
            return new AllocationResult([], [], []);
        }

        var manual = input.ManualEntries
            .Where(m => m.TopicId is not null)
            .Select(m => (m.TopicId!.Value, m.StartUtc, End: ManualEnd(m, input)))
            .Where(m => m.End > m.StartUtc)
            .ToList();
        var focused = input.Spans
            .Where(s => s.Kind == SpanKind.Focused
                && s.EndUtc > s.StartUtc
                && input.SignalSources.TryGetValue(s.SignalId, out var source)
                && !SignalSpecificity.IsContextOnly(source))
            .OrderBy(s => s.StartUtc)
            .ToList();
        var states = input.SessionStates.OrderBy(s => s.StartUtc).ToList();
        var assignments = input.Assignments.ToLookup(a => a.SignalId);

        var points = new SortedSet<DateTimeOffset> { from, to };
        void AddPoint(DateTimeOffset t)
        {
            if (t > from && t < to)
            {
                points.Add(t);
            }
        }

        foreach (var s in focused)
        {
            AddPoint(s.StartUtc);
            AddPoint(s.EndUtc);
        }

        foreach (var s in states)
        {
            AddPoint(s.StartUtc);
            AddPoint(s.EndUtc);
        }

        foreach (var m in manual)
        {
            AddPoint(m.StartUtc);
            AddPoint(m.End);
        }

        foreach (var a in input.Assignments.Where(a => a.IsScoped))
        {
            if (a.FromUtc is { } f)
            {
                AddPoint(f);
            }

            if (a.ToUtc is { } t)
            {
                AddPoint(t);
            }
        }

        var slices = new List<AllocationSlice>();
        var active = new List<Span>();
        var next = 0;
        var stateIndex = 0;
        var list = points.ToList();
        for (var i = 0; i + 1 < list.Count; i++)
        {
            var a = list[i];
            var b = list[i + 1];
            while (next < focused.Count && focused[next].StartUtc <= a)
            {
                active.Add(focused[next++]);
            }

            active.RemoveAll(s => s.EndUtc <= a);
            while (stateIndex < states.Count && states[stateIndex].EndUtc <= a)
            {
                stateIndex++;
            }

            var state = stateIndex < states.Count && states[stateIndex].StartUtc <= a ? states[stateIndex].State : (SessionState?)null;

            var manualTopics = manual.Where(m => m.StartUtc <= a && m.End > a).Select(m => m.Value).Distinct().ToList();
            if (manualTopics.Count > 0)
            {
                var share = 1.0 / manualTopics.Count;
                foreach (var topic in manualTopics)
                {
                    slices.Add(Slice(a, b, AllocationBucket.Topic, topic, share, isManual: true));
                }

                continue;
            }

            if (state != SessionState.Active || active.Count == 0)
            {
                continue;
            }

            var decided = (AllocationBucket.Unassigned, (long?)null);
            foreach (var span in active.OrderByDescending(s => SignalSpecificity.Of(input.SignalSources[s.SignalId])).ThenBy(s => s.SignalId))
            {
                var resolution = Resolve(assignments[span.SignalId], a);
                if (resolution.Item1 != AllocationBucket.Unassigned)
                {
                    decided = resolution;
                    break;
                }
            }

            slices.Add(Slice(a, b, decided.Item1, decided.Item2, 1.0, isManual: false));
        }

        return new AllocationResult(Merge(slices), [], []);
    }

    private static DateTimeOffset ManualEnd(ManualEntry entry, AllocationInput input)
    {
        if (entry.EndUtc is { } end)
        {
            return end;
        }

        var capped = input.Settings.ManualTimerMaxHours > 0
            ? entry.StartUtc + TimeSpan.FromHours(input.Settings.ManualTimerMaxHours)
            : input.NowUtc;
        return capped < input.NowUtc ? capped : input.NowUtc;
    }

    private static (AllocationBucket, long?) Resolve(IEnumerable<Assignment> assignments, DateTimeOffset at)
    {
        Assignment? unscoped = null;
        foreach (var assignment in assignments)
        {
            if (assignment.IsScoped)
            {
                if ((assignment.FromUtc is null || assignment.FromUtc <= at) && (assignment.ToUtc is null || at < assignment.ToUtc))
                {
                    return Map(assignment);
                }
            }
            else
            {
                unscoped ??= assignment;
            }
        }

        return unscoped is null ? (AllocationBucket.Unassigned, null) : Map(unscoped);
    }

    private static (AllocationBucket, long?) Map(Assignment assignment) => assignment.Disposition switch
    {
        Disposition.Topic when assignment.TopicId is not null => (AllocationBucket.Topic, assignment.TopicId),
        Disposition.Private => (AllocationBucket.Private, null),
        Disposition.Ignored => (AllocationBucket.Ignored, null),
        _ => (AllocationBucket.Unassigned, null),
    };

    private static AllocationSlice Slice(DateTimeOffset a, DateTimeOffset b, AllocationBucket bucket, long? topic, double share, bool isManual) => new()
    {
        StartUtc = a,
        EndUtc = b,
        Bucket = bucket,
        TopicId = topic,
        IsForeground = true,
        IsManual = isManual,
        WeightedShare = share,
        EqualShare = share,
        FullShare = 1.0,
        ForegroundOnlyShare = share,
    };

    private static List<AllocationSlice> Merge(List<AllocationSlice> slices)
    {
        var result = new List<AllocationSlice>();
        var open = new Dictionary<(AllocationBucket, long?, bool, double), int>();
        foreach (var slice in slices.OrderBy(s => s.StartUtc))
        {
            var key = (slice.Bucket, slice.TopicId, slice.IsManual, slice.WeightedShare);
            if (open.TryGetValue(key, out var index) && result[index].EndUtc == slice.StartUtc)
            {
                result[index] = result[index] with { EndUtc = slice.EndUtc };
                continue;
            }

            open[key] = result.Count;
            result.Add(slice);
        }

        return result;
    }
}

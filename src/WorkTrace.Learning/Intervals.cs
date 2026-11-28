namespace WorkTrace.Learning;

/// <summary>Half-open time intervals [Start, End).</summary>
internal readonly record struct Interval(DateTimeOffset Start, DateTimeOffset End)
{
    public TimeSpan Length => End > Start ? End - Start : TimeSpan.Zero;
}

internal static class Intervals
{
    /// <summary>Sorted, non-overlapping union. Intervals closer than <paramref name="joinGap"/> are joined.</summary>
    public static List<Interval> Union(IEnumerable<Interval> intervals, TimeSpan joinGap = default)
    {
        var sorted = intervals.Where(i => i.End > i.Start).OrderBy(i => i.Start).ToList();
        var result = new List<Interval>(sorted.Count);
        foreach (var interval in sorted)
        {
            if (result.Count > 0 && interval.Start <= result[^1].End + joinGap)
            {
                var last = result[^1];
                result[^1] = last with { End = interval.End > last.End ? interval.End : last.End };
            }
            else
            {
                result.Add(interval);
            }
        }

        return result;
    }

    public static TimeSpan Total(IReadOnlyList<Interval> union)
    {
        var total = TimeSpan.Zero;
        foreach (var interval in union)
        {
            total += interval.Length;
        }

        return total;
    }

    /// <summary>Length of the intersection of two unions (both sorted and disjoint).</summary>
    public static TimeSpan Overlap(IReadOnlyList<Interval> a, IReadOnlyList<Interval> b)
    {
        var total = TimeSpan.Zero;
        int i = 0, j = 0;
        while (i < a.Count && j < b.Count)
        {
            var start = a[i].Start > b[j].Start ? a[i].Start : b[j].Start;
            var end = a[i].End < b[j].End ? a[i].End : b[j].End;
            if (end > start)
            {
                total += end - start;
            }

            if (a[i].End < b[j].End)
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return total;
    }

    public static TimeSpan Overlap(IReadOnlyList<Interval> union, Interval window) => Overlap(union, [window]);
}

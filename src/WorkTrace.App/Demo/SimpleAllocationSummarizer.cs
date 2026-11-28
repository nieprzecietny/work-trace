using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Demo;

/// <summary>Demo stand-in for the summarizer: per bucket per local day, split at local midnight, then rounding.</summary>
public sealed class SimpleAllocationSummarizer : IAllocationSummarizer
{
    public IReadOnlyList<TopicTotal> Summarize(AllocationResult result, AllocationMode mode, TimeZoneInfo zone, RoundingRule rounding)
    {
        var acc = new Dictionary<(AllocationBucket, long?, DateOnly), (TimeSpan Duration, TimeSpan Foreground, TimeSpan Manual)>();
        foreach (var slice in result.Slices)
        {
            var start = slice.StartUtc;
            while (start < slice.EndUtc)
            {
                var local = TimeZoneInfo.ConvertTime(start, zone);
                var day = DateOnly.FromDateTime(local.DateTime);
                var nextMidnight = Services.Fmt.StartOfDayUtc(day.AddDays(1), zone);
                var end = nextMidnight < slice.EndUtc ? nextMidnight : slice.EndUtc;
                if (end <= start)
                {
                    end = slice.EndUtc;
                }

                var length = end - start;
                var duration = length * slice.ShareFor(mode);
                var key = (slice.Bucket, slice.Bucket == AllocationBucket.Topic ? slice.TopicId : null, day);
                var current = acc.GetValueOrDefault(key);
                acc[key] = (
                    current.Duration + duration,
                    current.Foreground + length * slice.ForegroundOnlyShare,
                    current.Manual + (slice.IsManual ? duration : TimeSpan.Zero));
                start = end;
            }
        }

        return [.. acc
            .OrderBy(kv => kv.Key.Item3)
            .ThenBy(kv => kv.Key.Item1)
            .ThenBy(kv => kv.Key.Item2)
            .Select(kv => new TopicTotal(kv.Key.Item1, kv.Key.Item2, kv.Key.Item3, Round(kv.Value.Duration, rounding), kv.Value.Foreground, kv.Value.Manual))];
    }

    internal static TimeSpan Round(TimeSpan value, RoundingRule rounding)
    {
        if (rounding.Minutes <= 0 || value <= TimeSpan.Zero)
        {
            return value;
        }

        var step = TimeSpan.FromMinutes(rounding.Minutes).Ticks;
        var steps = rounding.RoundUp
            ? Math.Ceiling((double)value.Ticks / step)
            : Math.Round((double)value.Ticks / step, MidpointRounding.AwayFromZero);
        return TimeSpan.FromTicks((long)steps * step);
    }
}

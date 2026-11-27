using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Core.Allocation;

/// <summary>
/// Totals per thread per local day (design section 4, "Summary"). Slices are split at local midnight of the
/// given zone; rounding applies to <see cref="TopicTotal.Duration"/> per thread per day. Rows whose three
/// durations are all zero after rounding are omitted.
/// </summary>
public sealed class AllocationSummarizer : IAllocationSummarizer
{
    public IReadOnlyList<TopicTotal> Summarize(
        AllocationResult result, AllocationMode mode, TimeZoneInfo zone, RoundingRule rounding)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(rounding);

        var totals = new Dictionary<(AllocationBucket Bucket, long? TopicId, DateOnly Day), Accumulator>();

        foreach (var slice in result.Slices)
        {
            var share = slice.ShareFor(mode);
            var start = slice.StartUtc.UtcTicks;
            var end = slice.EndUtc.UtcTicks;
            while (start < end)
            {
                var day = LocalDay(start, zone);
                var dayEnd = Math.Min(end, NextLocalMidnightUtc(day, start, zone));
                var length = (double)(dayEnd - start);

                var key = (slice.Bucket, slice.TopicId, day);
                if (!totals.TryGetValue(key, out var acc))
                {
                    acc = new Accumulator();
                    totals[key] = acc;
                }

                acc.Duration += length * share;
                acc.Foreground += length * slice.ForegroundOnlyShare;
                if (slice.IsManual)
                {
                    acc.Manual += length * share;
                }

                start = dayEnd;
            }
        }

        var step = Math.Max(0, (long)rounding.Minutes) * TimeSpan.TicksPerMinute;
        var rows = new List<TopicTotal>(totals.Count);
        foreach (var ((bucket, topicId, day), acc) in totals)
        {
            var duration = Round(ToTicks(acc.Duration), step, rounding.RoundUp);
            var foreground = ToTicks(acc.Foreground);
            var manual = ToTicks(acc.Manual);
            if (duration == 0 && foreground == 0 && manual == 0)
            {
                continue;
            }

            rows.Add(new TopicTotal(
                bucket,
                topicId,
                day,
                TimeSpan.FromTicks(duration),
                TimeSpan.FromTicks(foreground),
                TimeSpan.FromTicks(manual)));
        }

        rows.Sort(static (a, b) =>
        {
            var c = a.Day.CompareTo(b.Day);
            if (c != 0)
            {
                return c;
            }

            c = a.Bucket.CompareTo(b.Bucket);
            return c != 0 ? c : Nullable.Compare(a.TopicId, b.TopicId);
        });
        return rows;
    }

    internal static long Round(long ticks, long step, bool roundUp)
    {
        if (step <= 0 || ticks <= 0)
        {
            return Math.Max(0, ticks);
        }

        var whole = ticks / step;
        var remainder = ticks % step;
        if (remainder == 0)
        {
            return ticks;
        }

        // Nearest: midpoints round away from zero (durations are never negative).
        var up = roundUp || remainder * 2 >= step;
        return (up ? whole + 1 : whole) * step;
    }

    private static long ToTicks(double ticks) => (long)Math.Round(ticks, MidpointRounding.AwayFromZero);

    private static DateOnly LocalDay(long utcTicks, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(new DateTime(utcTicks, DateTimeKind.Utc), zone);
        return DateOnly.FromDateTime(local);
    }

    /// <summary>UTC instant at which the local day after <paramref name="day"/> begins.</summary>
    private static long NextLocalMidnightUtc(DateOnly day, long afterUtcTicks, TimeZoneInfo zone)
    {
        var local = day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);

        // In zones whose clocks jump at midnight the local midnight may not exist; the day then starts at the
        // first valid local instant.
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }

        var utc = TimeZoneInfo.ConvertTimeToUtc(local, zone).Ticks;

        // Guard against ambiguous local times mapping to an instant not after the current position.
        return utc > afterUtcTicks ? utc : afterUtcTicks + TimeSpan.TicksPerDay;
    }

    private sealed class Accumulator
    {
        public double Duration;
        public double Foreground;
        public double Manual;
    }
}

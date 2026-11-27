using WorkTrace.Core.Model;

namespace WorkTrace.Core.Tests.Allocation;

/// <summary>Checks the design invariants on any result, independently of how the engine computes it.</summary>
internal static class Invariants
{
    private const double Eps = 1e-9;

    public static void AssertHold(AllocationInput input, AllocationResult result)
    {
        var from = input.FromUtc;
        var to = input.ToUtc;
        var slices = result.Slices;

        foreach (var s in slices)
        {
            Assert.True(s.StartUtc >= from && s.EndUtc <= to, $"slice {s} outside the range");
            Assert.True(s.EndUtc > s.StartUtc, $"empty slice {s}");
            Assert.Equal(s.Bucket == AllocationBucket.Topic, s.TopicId is not null);
            Assert.Equal(1.0, s.FullShare);
            foreach (var share in new[] { s.WeightedShare, s.EqualShare, s.ForegroundOnlyShare })
            {
                Assert.InRange(share, 0.0, 1.0 + Eps);
            }
        }

        // One thread never has two overlapping slices; adjacent identical slices are merged.
        foreach (var group in slices.GroupBy(s => (s.Bucket, s.TopicId)))
        {
            var ordered = group.OrderBy(s => s.StartUtc).ToList();
            for (var i = 1; i < ordered.Count; i++)
            {
                var a = ordered[i - 1];
                var b = ordered[i];
                Assert.True(b.StartUtc >= a.EndUtc, $"overlapping slices {a} and {b}");
                var identical = a.IsForeground == b.IsForeground && a.IsManual == b.IsManual
                    && a.WeightedShare == b.WeightedShare && a.EqualShare == b.EqualShare
                    && a.ForegroundOnlyShare == b.ForegroundOnlyShare;
                Assert.False(identical && a.EndUtc == b.StartUtc, $"unmerged adjacent slices {a} and {b}");
            }
        }

        var cuts = slices.SelectMany(s => new[] { s.StartUtc, s.EndUtc })
            .Concat(result.Gaps.SelectMany(g => new[] { g.StartUtc, g.EndUtc }))
            .Append(from).Append(to)
            .Distinct().Order().ToList();
        for (var i = 0; i < cuts.Count - 1; i++)
        {
            var mid = cuts[i] + (cuts[i + 1] - cuts[i]) / 2;
            var covering = slices.Where(s => s.StartUtc <= mid && mid < s.EndUtc).ToList();
            if (covering.Count == 0)
            {
                continue;
            }

            Assert.Equal(1.0, covering.Sum(s => s.WeightedShare), 9);
            Assert.Equal(1.0, covering.Sum(s => s.EqualShare), 9);
            var expectedFo = covering.Any(s => s.IsForeground) ? 1.0 : 0.0;
            Assert.Equal(expectedFo, covering.Sum(s => s.ForegroundOnlyShare), 9);

            // Nothing accrues in Locked, Suspended, Paused or untracked time without a manual entry.
            var state = StateAt(input, mid);
            if (state is not (SessionState.Active or SessionState.Idle))
            {
                Assert.True(ManualTopicAt(input, mid), $"accrual at {mid:O} in state {state?.ToString() ?? "none"}");
            }

            Assert.DoesNotContain(result.Gaps, g => g.StartUtc <= mid && mid < g.EndUtc);
        }

        foreach (var gap in result.Gaps)
        {
            Assert.True(gap.StartUtc >= from && gap.EndUtc <= to);
            Assert.True(gap.EndUtc - gap.StartUtc >= TimeSpan.FromMinutes(input.Settings.MinGapMinutes));
        }
    }

    private static SessionState? StateAt(AllocationInput input, DateTimeOffset t) =>
        input.SessionStates.Where(s => s.StartUtc <= t && t < s.EndUtc)
            .OrderByDescending(s => s.StartUtc).ThenByDescending(s => s.Id)
            .Select(s => (SessionState?)s.State).FirstOrDefault();

    private static bool ManualTopicAt(AllocationInput input, DateTimeOffset t) =>
        input.ManualEntries.Any(e =>
        {
            if (e.TopicId is null)
            {
                return false;
            }

            var hours = input.Settings.ManualTimerMaxHours;
            var end = e.EndUtc ?? (hours > 0 ? Min(input.NowUtc, e.StartUtc + TimeSpan.FromHours(hours)) : input.NowUtc);
            return e.StartUtc <= t && t < end;
        });

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}

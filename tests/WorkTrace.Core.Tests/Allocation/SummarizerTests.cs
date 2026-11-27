using Microsoft.Extensions.DependencyInjection;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Allocation;
using WorkTrace.Core.Model;

namespace WorkTrace.Core.Tests.Allocation;

public sealed class SummarizerTests
{
    private static readonly TimeZoneInfo Warsaw = FindWarsaw();

    private static TimeZoneInfo FindWarsaw()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Central European Standard Time");
        }
    }

    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 0) =>
        new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    private static AllocationSlice Slice(
        DateTimeOffset start, DateTimeOffset end, long? topic = 1, double weighted = 1, double fo = 1,
        bool manual = false, bool foreground = true, AllocationBucket bucket = AllocationBucket.Topic) => new()
        {
            StartUtc = start,
            EndUtc = end,
            Bucket = bucket,
            TopicId = topic,
            IsForeground = foreground,
            IsManual = manual,
            WeightedShare = weighted,
            EqualShare = weighted,
            FullShare = 1,
            ForegroundOnlyShare = fo,
        };

    private static IReadOnlyList<TopicTotal> Summarize(
        AllocationMode mode, RoundingRule rounding, params AllocationSlice[] slices) =>
        new AllocationSummarizer().Summarize(new AllocationResult(slices, [], []), mode, Warsaw, rounding);

    [Fact]
    public void SliceAcrossLocalMidnight_IsSplitInLocalTime()
    {
        // 23:30 UTC on 2 March is 00:30 CET on 3 March: the split is at 23:00 UTC.
        var totals = Summarize(AllocationMode.Weighted, RoundingRule.None, Slice(Utc(3, 2, 22), Utc(3, 2, 23, 30)));

        Assert.Equal(2, totals.Count);
        Assert.Equal((new DateOnly(2026, 3, 2), TimeSpan.FromHours(1)), (totals[0].Day, totals[0].Duration));
        Assert.Equal((new DateOnly(2026, 3, 3), TimeSpan.FromMinutes(30)), (totals[1].Day, totals[1].Duration));
    }

    [Fact]
    public void SpringForwardDay_Has23Hours()
    {
        // 29 March 2026: CET -> CEST. Local midnights are 28 Mar 23:00 UTC and 29 Mar 22:00 UTC.
        var totals = Summarize(AllocationMode.Weighted, RoundingRule.None, Slice(Utc(3, 28, 22), Utc(3, 30, 0)));

        Assert.Equal(
            [
                (new DateOnly(2026, 3, 28), TimeSpan.FromHours(1)),
                (new DateOnly(2026, 3, 29), TimeSpan.FromHours(23)),
                (new DateOnly(2026, 3, 30), TimeSpan.FromHours(2)),
            ],
            totals.Select(t => (t.Day, t.Duration)));
    }

    [Fact]
    public void FallBackDay_Has25Hours()
    {
        // 25 October 2026: CEST -> CET. Local midnights are 24 Oct 22:00 UTC and 25 Oct 23:00 UTC.
        var totals = Summarize(AllocationMode.Weighted, RoundingRule.None, Slice(Utc(10, 24, 22), Utc(10, 25, 23)));

        var total = Assert.Single(totals);
        Assert.Equal(new DateOnly(2026, 10, 25), total.Day);
        Assert.Equal(TimeSpan.FromHours(25), total.Duration);
    }

    [Fact]
    public void DurationForegroundAndManualDurations_FollowTheMode()
    {
        var totals = Summarize(
            AllocationMode.Weighted,
            RoundingRule.None,
            Slice(Utc(3, 2, 8), Utc(3, 2, 9), weighted: 0.7, fo: 1),
            Slice(Utc(3, 2, 9), Utc(3, 2, 10), weighted: 0.5, fo: 0.5, manual: true),
            Slice(Utc(3, 2, 10), Utc(3, 2, 11), weighted: 0.3, fo: 0, foreground: false));

        var total = Assert.Single(totals);
        Assert.Equal(TimeSpan.FromMinutes(42 + 30 + 18), total.Duration);
        Assert.Equal(TimeSpan.FromMinutes(60 + 30), total.ForegroundDuration);
        Assert.Equal(TimeSpan.FromMinutes(30), total.ManualDuration);

        var full = Assert.Single(Summarize(AllocationMode.Full, RoundingRule.None, Slice(Utc(3, 2, 8), Utc(3, 2, 9), weighted: 0.7)));
        Assert.Equal(TimeSpan.FromHours(1), full.Duration);
    }

    [Fact]
    public void TotalsAreSeparatePerBucketAndTopic()
    {
        var totals = Summarize(
            AllocationMode.Weighted,
            RoundingRule.None,
            Slice(Utc(3, 2, 8), Utc(3, 2, 9), topic: 2),
            Slice(Utc(3, 2, 9), Utc(3, 2, 10), topic: 1),
            Slice(Utc(3, 2, 10), Utc(3, 2, 11), topic: null, bucket: AllocationBucket.Private),
            Slice(Utc(3, 2, 11), Utc(3, 2, 12), topic: 1));

        Assert.Equal(
            [(AllocationBucket.Topic, (long?)1, 120.0), (AllocationBucket.Topic, 2, 60), (AllocationBucket.Private, null, 60)],
            totals.Select(t => (t.Bucket, t.TopicId, t.Duration.TotalMinutes)));
    }

    [Theory]
    [InlineData(60, true, 60)]
    [InlineData(61, true, 75)]
    [InlineData(74.99, true, 75)]
    [InlineData(67.49, false, 60)]
    [InlineData(67.5, false, 75)]
    [InlineData(68, false, 75)]
    [InlineData(1, false, 0)]
    [InlineData(7.5, false, 15)]
    [InlineData(0.01, true, 15)]
    public void Rounding_PerThreadPerDay(double minutes, bool up, double expected)
    {
        var start = Utc(3, 2, 8);
        // Two slices on the same day: rounding applies to their sum, not to each slice.
        var half = TimeSpan.FromTicks((long)(minutes * TimeSpan.TicksPerMinute / 2));
        var totals = Summarize(
            AllocationMode.Weighted,
            new RoundingRule(15, up),
            Slice(start, start + half),
            Slice(start + TimeSpan.FromHours(2), start + TimeSpan.FromHours(2) + TimeSpan.FromTicks((long)(minutes * TimeSpan.TicksPerMinute)) - half));

        Assert.Equal(TimeSpan.FromMinutes(expected), Assert.Single(totals).Duration);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rounding_ZeroStaysZero(bool up)
    {
        // A released private foreground: zero weighted time, but foreground time.
        var totals = Summarize(
            AllocationMode.Weighted,
            new RoundingRule(15, up),
            Slice(Utc(3, 2, 8), Utc(3, 2, 9), topic: null, bucket: AllocationBucket.Private, weighted: 0, fo: 1));

        var total = Assert.Single(totals);
        Assert.Equal(TimeSpan.Zero, total.Duration);
        Assert.Equal(TimeSpan.FromHours(1), total.ForegroundDuration);
    }

    [Fact]
    public void RowsWithNothingAtAll_AreOmitted()
    {
        var totals = Summarize(
            AllocationMode.ForegroundOnly,
            new RoundingRule(15, true),
            Slice(Utc(3, 2, 8), Utc(3, 2, 9), weighted: 0.3, fo: 0, foreground: false));

        Assert.Empty(totals);
    }

    [Fact]
    public void EngineOutputSummarizes()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Scenario.Acme)
            .Active(0, 60).Focus(1, 0, 60)
            .Manual(1, Scenario.Globex, 20, 40)
            .Run(0, 60);

        var totals = new AllocationSummarizer().Summarize(o.Result, AllocationMode.Weighted, Warsaw, RoundingRule.None);
        var acme = totals.Single(t => t.TopicId == Scenario.Acme);
        var globex = totals.Single(t => t.TopicId == Scenario.Globex);
        Assert.Equal(TimeSpan.FromMinutes(46), acme.Duration);
        Assert.Equal(TimeSpan.FromMinutes(40), acme.ForegroundDuration);
        Assert.Equal(TimeSpan.Zero, acme.ManualDuration);
        Assert.Equal(TimeSpan.FromMinutes(14), globex.Duration);
        Assert.Equal(TimeSpan.FromMinutes(14), globex.ManualDuration);
        Assert.Equal(TimeSpan.FromMinutes(20), globex.ForegroundDuration);
    }
}

public sealed class RegistrationTests
{
    [Fact]
    public void AddWorkTraceAllocation_RegistersEngineAndSummarizerAsSingletons()
    {
        var services = new ServiceCollection().AddWorkTraceAllocation().AddWorkTraceAllocation();

        var engine = Assert.Single(services, d => d.ServiceType == typeof(IAllocationEngine));
        Assert.Equal(ServiceLifetime.Singleton, engine.Lifetime);
        Assert.Equal(typeof(AllocationEngine), engine.ImplementationType);

        var summarizer = Assert.Single(services, d => d.ServiceType == typeof(IAllocationSummarizer));
        Assert.Equal(ServiceLifetime.Singleton, summarizer.Lifetime);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(ISpanTracker));
    }
}

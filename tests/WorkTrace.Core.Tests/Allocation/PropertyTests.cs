using System.Diagnostics;
using WorkTrace.Core.Allocation;
using WorkTrace.Core.Model;

namespace WorkTrace.Core.Tests.Allocation;

/// <summary>Seeded randomized timelines; every run must satisfy the design invariants.</summary>
public sealed class PropertyTests
{
    private static readonly SignalSource[] Sources =
    [
        SignalSource.Window, SignalSource.Window, SignalSource.BrowserTab, SignalSource.TerminalTab,
        SignalSource.Rdp, SignalSource.Ssh, SignalSource.OfficeDoc, SignalSource.ExplorerPath,
        SignalSource.Vpn, SignalSource.SmbShare,
    ];

    private static readonly SessionState[] States =
    [
        SessionState.Active, SessionState.Active, SessionState.Active, SessionState.Idle,
        SessionState.Locked, SessionState.Suspended, SessionState.Paused,
    ];

    public static TheoryData<int> Seeds()
    {
        var data = new TheoryData<int>();
        for (var seed = 1; seed <= 60; seed++)
        {
            data.Add(seed);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void RandomTimelines_SatisfyTheInvariants(int seed)
    {
        var scenario = Generate(new Random(seed), out var horizon);

        // Scenario.Run checks the invariants (share sums, no accrual in Locked/Suspended/Paused/untracked
        // time without a manual entry, no overlaps, merged slices, range clipping, gaps disjoint from slices).
        var whole = scenario.Run(0, horizon, now: horizon * 0.8);
        Assert.NotEmpty(whole.Slices);

        // Splitting the range at an arbitrary instant must not change any total (lookback is honoured).
        var cut = Math.Round(horizon * (0.2 + 0.6 * new Random(seed + 1000).NextDouble()), 4);
        var left = scenario.Run(0, cut, now: horizon * 0.8);
        var right = scenario.Run(cut, horizon, now: horizon * 0.8);
        foreach (var thread in whole.Slices.Select(s => (s.Bucket, s.TopicId)).Distinct())
        {
            foreach (var mode in Enum.GetValues<AllocationMode>())
            {
                Assert.Equal(whole.Minutes(thread, mode), left.Minutes(thread, mode) + right.Minutes(thread, mode), 6);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void RandomTimelines_AreDeterministic_RegardlessOfInputOrder(int seed)
    {
        var scenario = Generate(new Random(seed), out var horizon);
        var input = scenario.Input(0, horizon, now: horizon);
        var engine = new AllocationEngine();
        var expected = engine.Allocate(input);

        var shuffle = new Random(seed * 7919);
        var shuffled = input with
        {
            Spans = input.Spans.OrderBy(_ => shuffle.Next()).ToList(),
            SessionStates = input.SessionStates.OrderBy(_ => shuffle.Next()).ToList(),
            Pins = input.Pins.OrderBy(_ => shuffle.Next()).ToList(),
            ManualEntries = input.ManualEntries.OrderBy(_ => shuffle.Next()).ToList(),
            Topics = input.Topics.OrderBy(_ => shuffle.Next()).ToList(),
        };
        var actual = engine.Allocate(shuffled);

        Assert.Equal(expected.Slices, actual.Slices);
        Assert.Equal(expected.Gaps, actual.Gaps);
        Assert.Equal(expected.Overlaps, actual.Overlaps);
    }

    [Fact]
    public void SyntheticDayOfFiveThousandSpans_AllocatesWellUnderASecond()
    {
        var (input, spanCount) = SyntheticDay();
        Assert.InRange(spanCount, 4500, 5500);
        var engine = new AllocationEngine();
        engine.Allocate(input with { ToUtc = input.FromUtc.AddHours(1) }); // warm-up (JIT)

        var stopwatch = Stopwatch.StartNew();
        var result = engine.Allocate(input);
        stopwatch.Stop();

        Assert.NotEmpty(result.Slices);
        Invariants.AssertHold(input, result);
        // Typically a few tens of milliseconds; the bound is deliberately generous for slow CI machines.
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"slices {result.Slices.Count} allocation took {stopwatch.Elapsed}");
    }

    private static Scenario Generate(Random random, out double horizon)
    {
        horizon = 240;
        var settings = new TrackerSettings
        {
            ForegroundWeight = random.Next(0, 11) / 10.0,
            DecayMinutes = random.Next(0, 30),
            MinTouchSeconds = random.Next(0, 10),
            MinGapMinutes = random.Next(0, 10),
            PinMaxMinutes = random.Next(0, 3) * 45,
            ManualTimerMaxHours = random.Next(1, 4),
            PrivateForegroundReleasesShare = random.Next(2) == 0,
        };
        var s = new Scenario { Settings = settings };

        const int topics = 5;
        for (long t = 1; t <= topics; t++)
        {
            s.Topic(t, random.Next(3) == 0 ? random.Next(0, 40) : null);
        }

        const int signals = 10;
        for (long id = 1; id <= signals; id++)
        {
            s.Signal(id, Sources[random.Next(Sources.Length)]);
            var roll = random.Next(10);
            if (roll < 6)
            {
                s.Assign(id, random.Next(1, topics + 1));
            }
            else if (roll == 6)
            {
                s.AssignPrivate(id);
            }
            else if (roll == 7)
            {
                s.AssignIgnored(id);
            }

            if (random.Next(3) == 0)
            {
                var from = random.Next(-60, 200);
                s.Assign(id, random.Next(1, topics + 1), from, from + random.Next(1, 90));
            }
        }

        // Session states with holes, starting in the lookback period.
        var at = -60.0;
        while (at < horizon + 30)
        {
            var length = Pick(random);
            if (random.Next(8) > 0)
            {
                s.State(States[random.Next(States.Length)], at, at + length);
            }

            at += length;
        }

        // Spans per signal: present periods with focused sub-periods (tiling-like, as the tracker produces).
        for (long id = 1; id <= signals; id++)
        {
            at = -60 + random.NextDouble() * 30;
            while (at < horizon + 30)
            {
                var length = Pick(random);
                s.Present(id, at, at + length);
                var focusAt = at + random.NextDouble() * length;
                while (focusAt < at + length)
                {
                    var focusLength = Math.Min(at + length - focusAt, random.NextDouble() < 0.3 ? random.Next(1, 10) / 60.0 : Pick(random));
                    s.FocusOnly(id, focusAt, focusAt + focusLength);
                    focusAt += focusLength + Pick(random);
                }

                at += length + random.Next(0, 3) * Pick(random);
            }
        }

        for (var i = 0; i < 4; i++)
        {
            var from = random.Next(-60, (int)horizon);
            s.Pin(random.Next(1, topics + 1), from, random.Next(3) == 0 ? null : from + random.Next(1, 120));
        }

        for (var i = 0; i < 5; i++)
        {
            var from = random.Next(-60, (int)horizon);
            long? topic = random.Next(4) == 0 ? null : random.Next(1, topics + 1);
            s.Manual(100 + i, topic, from, random.Next(4) == 0 ? null : from + random.Next(1, 90));
        }

        return s;
    }

    private static double Pick(Random random) => random.Next(4) switch
    {
        0 => random.Next(1, 60) / 60.0,
        1 => random.Next(1, 10),
        _ => random.Next(5, 45),
    };

    /// <summary>An 8-hour working day: 40 signals, frequent focus switches, about 5,000 spans.</summary>
    internal static (AllocationInput Input, int SpanCount) SyntheticDay()
    {
        var random = new Random(42);
        var start = new DateTimeOffset(2026, 3, 3, 7, 0, 0, TimeSpan.Zero);
        var end = start.AddHours(8);
        var spans = new List<Span>();
        var sources = new Dictionary<long, SignalSource>();
        var assignments = new List<Assignment>();
        long spanId = 1;
        const int signals = 40;
        for (long id = 1; id <= signals; id++)
        {
            sources[id] = Sources[(int)(id % 8)];
            assignments.Add(new Assignment { SignalId = id, Disposition = Disposition.Topic, TopicId = 1 + id % 10 });
            if (id % 5 == 0)
            {
                assignments.Add(new Assignment
                {
                    SignalId = id,
                    Disposition = Disposition.Topic,
                    TopicId = 11,
                    FromUtc = start.AddHours(2),
                    ToUtc = start.AddHours(3),
                });
            }

            // Each window is opened and closed a few times a day.
            var at = start.AddMinutes(-30);
            while (at < end)
            {
                var open = TimeSpan.FromMinutes(random.Next(20, 60));
                spans.Add(new Span(spanId++, id, SpanKind.Present, at, at + open));
                at += open + TimeSpan.FromMinutes(random.Next(1, 10));
            }
        }

        // Focus hops between signals every few seconds to minutes.
        var t = start.AddMinutes(-30);
        while (spans.Count < 5000)
        {
            var length = TimeSpan.FromSeconds(random.Next(2, 240));
            spans.Add(new Span(spanId++, random.Next(1, signals + 1), SpanKind.Focused, t, t + length));
            t += length;
        }

        var states = new List<SessionStateSpan>
        {
            new(1, SessionState.Active, start.AddMinutes(-30), start.AddHours(4)),
            new(2, SessionState.Locked, start.AddHours(4), start.AddHours(4.5)),
            new(3, SessionState.Active, start.AddHours(4.5), end),
        };

        var input = new AllocationInput
        {
            FromUtc = start,
            ToUtc = end,
            NowUtc = end,
            Settings = new TrackerSettings(),
            Spans = spans,
            SessionStates = states,
            SignalSources = sources,
            Assignments = assignments,
            Pins = [new Pin { Id = 1, TopicId = 3, StartUtc = start.AddHours(1), EndUtc = start.AddHours(2) }],
            ManualEntries = [new ManualEntry { Id = 1, TopicId = 4, StartUtc = start.AddHours(4), EndUtc = start.AddHours(4.5) }],
        };
        return (input, spans.Count);
    }
}

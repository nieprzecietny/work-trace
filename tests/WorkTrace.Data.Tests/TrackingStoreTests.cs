using System.Diagnostics;
using Xunit.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Data.Tests;

public sealed class TrackingStoreTests(ITestOutputHelper output) : DbTestBase
{
    [Fact]
    public async Task Start_heartbeat_stop_produces_one_closed_span()
    {
        var a = Sig("acme-invoice.xlsx", attributes: ("host", "fs01.acme.test"));
        await Apply(T(0), started: [Start(a, SpanKind.Present, T(0)), Start(a, SpanKind.Focused, T(0))]);
        await Apply(T(2));
        await Apply(T(4));
        await Apply(T(6), stopped: [Stop(a, SpanKind.Focused, T(6))]);
        await Apply(T(8));

        var spans = await AllSpans();
        var focused = Assert.Single(spans, s => s.Kind == SpanKind.Focused);
        Assert.Equal(T(0), focused.StartUtc);
        Assert.Equal(T(6), focused.EndUtc);
        var present = Assert.Single(spans, s => s.Kind == SpanKind.Present);
        Assert.Equal(T(8), present.EndUtc);
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM span WHERE is_open = 1"));

        var signal = await SignalByKey("acme-invoice.xlsx");
        Assert.Equal(T(0), signal.FirstSeenUtc);
        Assert.Equal(T(8), signal.LastSeenUtc);
        Assert.Equal("fs01.acme.test", signal.Attributes["host"]);
        Assert.Equal(PrivacyClass.Business, signal.Privacy);
    }

    [Fact]
    public async Task Stopping_a_span_that_is_not_open_is_a_noop()
    {
        var a = Sig("acme");
        await Apply(T(0), stopped: [Stop(a, SpanKind.Focused, T(0))]);
        Assert.Empty(await Tracking.GetAllSignalsAsync());

        await Apply(T(2), started: [Start(a, SpanKind.Present, T(2))]);
        await Apply(T(4), stopped: [Stop(a, SpanKind.Focused, T(4))]);
        var present = Assert.Single(await AllSpans());
        Assert.Equal(SpanKind.Present, present.Kind);
        Assert.Equal(T(4), present.EndUtc);
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM span WHERE is_open = 1"));
    }

    [Fact]
    public async Task Starting_an_open_span_keeps_the_existing_one()
    {
        var a = Sig("acme");
        await Apply(T(0), started: [Start(a, SpanKind.Focused, T(0))]);
        await Apply(T(2), started: [Start(a, SpanKind.Focused, T(2))]);
        await Apply(T(4));

        var span = Assert.Single(await AllSpans());
        Assert.Equal(T(0), span.StartUtc);
        Assert.Equal(T(4), span.EndUtc);
    }

    [Fact]
    public async Task Stop_then_start_in_same_delta_tiles_spans()
    {
        var a = Sig("acme");
        await Apply(T(0), started: [Start(a, SpanKind.Focused, T(0))]);
        await Apply(T(2), started: [Start(a, SpanKind.Focused, T(2))], stopped: [Stop(a, SpanKind.Focused, T(2))]);
        await Apply(T(4));

        var spans = (await AllSpans()).OrderBy(s => s.StartUtc).ToList();
        Assert.Equal(2, spans.Count);
        Assert.Equal(spans[0].EndUtc, spans[1].StartUtc);
        Assert.Equal(T(4), spans[1].EndUtc);
    }

    [Fact]
    public async Task Discontinuity_ends_session_row_at_existing_end_and_opens_new_one()
    {
        var a = Sig("acme");
        await Apply(T(0), started: [Start(a, SpanKind.Focused, T(0))]);
        await Apply(T(2));

        // Sleep: the tracker stops spans at the last known time and flags the discontinuity.
        await Apply(T(600), stopped: [Stop(a, SpanKind.Focused, T(2))], discontinuity: true,
            started: [Start(a, SpanKind.Focused, T(600))]);
        await Apply(T(602));

        var states = (await Tracking.GetSessionStatesAsync(T(-1), T(1000))).OrderBy(s => s.StartUtc).ToList();
        Assert.Equal(2, states.Count);
        Assert.Equal((T(0), T(2)), (states[0].StartUtc, states[0].EndUtc));
        Assert.Equal((T(600), T(602)), (states[1].StartUtc, states[1].EndUtc));
        Assert.All(states, s => Assert.Equal(SessionState.Active, s.State));

        var spans = (await AllSpans()).OrderBy(s => s.StartUtc).ToList();
        Assert.Equal((T(0), T(2)), (spans[0].StartUtc, spans[0].EndUtc));
        Assert.Equal((T(600), T(602)), (spans[1].StartUtc, spans[1].EndUtc));
    }

    [Fact]
    public async Task Session_state_extends_while_unchanged_and_splits_on_change()
    {
        await Apply(T(0));
        await Apply(T(2));
        await Apply(T(4), SessionState.Idle);
        await Apply(T(6), SessionState.Idle);
        await Apply(T(8), SessionState.Locked);

        var states = (await Tracking.GetSessionStatesAsync(T(-1), T(100))).OrderBy(s => s.StartUtc).ToList();
        Assert.Equal(3, states.Count);
        Assert.Equal((SessionState.Active, T(0), T(4)), (states[0].State, states[0].StartUtc, states[0].EndUtc));
        Assert.Equal((SessionState.Idle, T(4), T(8)), (states[1].State, states[1].StartUtc, states[1].EndUtc));
        Assert.Equal((SessionState.Locked, T(8), T(8)), (states[2].State, states[2].StartUtc, states[2].EndUtc));
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM session_state WHERE is_open = 1"));
    }

    [Fact]
    public async Task Heartbeat_refreshes_last_seen_of_signals_with_open_spans_only()
    {
        var open = Sig("acme-open");
        var closed = Sig("acme-closed");
        await Apply(T(0), started: [Start(open, SpanKind.Present, T(0)), Start(closed, SpanKind.Present, T(0))]);
        await Apply(T(2), stopped: [Stop(closed, SpanKind.Present, T(2))]);
        await Apply(T(10));

        Assert.Equal(T(10), (await SignalByKey("acme-open")).LastSeenUtc);
        Assert.Equal(T(2), (await SignalByKey("acme-closed")).LastSeenUtc);
    }

    [Fact]
    public async Task Upsert_merges_attributes_and_refreshes_display_name()
    {
        var a1 = Sig("acme-doc", display: "Old name", attributes: [("host", "h1.acme.test"), ("user", "jan")]);
        await Apply(T(0), started: [Start(a1, SpanKind.Present, T(0))]);

        var a2 = Sig("acme-doc", display: "New name", attributes: [("host", "h2.acme.test"), ("path", @"C:\acme\x")]);
        await Apply(T(2), updates: [a2]);

        var s = await SignalByKey("acme-doc");
        Assert.Equal("New name", s.DisplayName);
        Assert.Equal("h2.acme.test", s.Attributes["host"]);
        Assert.Equal("jan", s.Attributes["user"]);
        Assert.Equal(@"C:\acme\x", s.Attributes["path"]);
        Assert.Equal(T(2), s.LastSeenUtc);
        Assert.Equal(T(0), s.FirstSeenUtc);
    }

    [Fact]
    public async Task Privacy_incoming_unknown_never_overwrites_but_other_values_do()
    {
        await Apply(T(0), started: [Start(Sig("globex.test", PrivacyClass.Unknown, SignalSource.BrowserTab, "chrome"), SpanKind.Present, T(0))]);
        var id = (await SignalByKey("globex.test", "chrome", SignalSource.BrowserTab)).Id;

        // User triages it as Business; the gate keeps reporting Unknown.
        await Tracking.SetPrivacyAsync(id, PrivacyClass.Business);
        await Apply(T(2), updates: [Sig("globex.test", PrivacyClass.Unknown, SignalSource.BrowserTab, "chrome")]);
        Assert.Equal(PrivacyClass.Business, (await Tracking.FindSignalAsync(id))!.Privacy);

        // A gate rule decides Ignored: overwrites.
        await Apply(T(4), updates: [Sig("globex.test", PrivacyClass.Ignored, SignalSource.BrowserTab, "chrome")]);
        Assert.Equal(PrivacyClass.Ignored, (await Tracking.FindSignalAsync(id))!.Privacy);

        // Started with Unknown again: still kept.
        await Apply(T(6), started: [Start(Sig("globex.test", PrivacyClass.Unknown, SignalSource.BrowserTab, "chrome"), SpanKind.Focused, T(6))]);
        Assert.Equal(PrivacyClass.Ignored, (await Tracking.FindSignalAsync(id))!.Privacy);
    }

    [Fact]
    public async Task SetPrivacy_rejects_private()
    {
        await Apply(T(0), started: [Start(Sig("acme"), SpanKind.Present, T(0))]);
        var id = (await SignalByKey("acme")).Id;
        await Assert.ThrowsAsync<ArgumentException>(() => Tracking.SetPrivacyAsync(id, PrivacyClass.Private));
        await Tracking.SetPrivacyAsync(id, PrivacyClass.Ignored);
        Assert.Equal(PrivacyClass.Ignored, (await Tracking.FindSignalAsync(id))!.Privacy);
    }

    [Fact]
    public async Task Span_queries_return_overlapping_unclipped_spans()
    {
        var a = Sig("acme");
        var b = Sig("globex");
        await Apply(T(0), started: [Start(a, SpanKind.Focused, T(0))]);
        await Apply(T(10), stopped: [Stop(a, SpanKind.Focused, T(10))], started: [Start(b, SpanKind.Focused, T(10))]);
        await Apply(T(20), stopped: [Stop(b, SpanKind.Focused, T(20))]);

        Assert.Single(await Tracking.GetSpansAsync(T(-5), T(5)));
        var overlap = Assert.Single(await Tracking.GetSpansAsync(T(5), T(8)));
        Assert.Equal((T(0), T(10)), (overlap.StartUtc, overlap.EndUtc));
        Assert.Equal(2, (await Tracking.GetSpansAsync(T(9), T(11))).Count);

        // Half-open: a span ending at `from` or starting at `to` does not overlap.
        Assert.Equal(b.Identity, (await Tracking.FindSignalAsync(Assert.Single(await Tracking.GetSpansAsync(T(10), T(15))).SignalId))!.Identity);
        Assert.Single(await Tracking.GetSpansAsync(T(5), T(10)));
        Assert.Empty(await Tracking.GetSpansAsync(T(20), T(30)));
        Assert.Single(await Tracking.GetSessionStatesAsync(T(5), T(6)));
        Assert.Empty(await Tracking.GetSessionStatesAsync(T(20), T(30)));
    }

    [Fact]
    public async Task Usage_clips_to_range_and_counts_active_days()
    {
        var a = Sig("acme");
        var day0 = new DateTimeOffset(2026, 3, 2, 23, 0, 0, TimeSpan.Zero);
        // Focused 23:00 -> 01:00 next day, present 22:00 -> 02:00.
        await Apply(day0.AddHours(-1), started: [Start(a, SpanKind.Present, day0.AddHours(-1))]);
        await Apply(day0, started: [Start(a, SpanKind.Focused, day0)]);
        await Apply(day0.AddHours(2), stopped: [Stop(a, SpanKind.Focused, day0.AddHours(2))]);
        await Apply(day0.AddHours(3), stopped: [Stop(a, SpanKind.Present, day0.AddHours(3))]);
        // Another focused span three days later.
        await Apply(day0.AddDays(3), started: [Start(a, SpanKind.Focused, day0.AddDays(3))]);
        await Apply(day0.AddDays(3).AddMinutes(30), stopped: [Stop(a, SpanKind.Focused, day0.AddDays(3).AddMinutes(30))]);

        var all = Assert.Single(await Tracking.GetUsageAsync(day0.AddDays(-1), day0.AddDays(5)));
        Assert.Equal(TimeSpan.FromMinutes(150), all.Focused);
        Assert.Equal(TimeSpan.FromHours(4), all.Present);
        Assert.Equal(3, all.ActiveDays);
        Assert.Equal(day0.AddDays(3).AddMinutes(30), all.LastSeenUtc);

        // Clipped to [23:30, 00:30).
        var clipped = Assert.Single(await Tracking.GetUsageAsync(day0.AddMinutes(30), day0.AddMinutes(90)));
        Assert.Equal(TimeSpan.FromHours(1), clipped.Focused);
        Assert.Equal(TimeSpan.FromHours(1), clipped.Present);
        Assert.Equal(2, clipped.ActiveDays);

        // Ends exactly at midnight: one day only.
        var beforeMidnight = Assert.Single(await Tracking.GetUsageAsync(day0, day0.AddHours(1)));
        Assert.Equal(1, beforeMidnight.ActiveDays);

        Assert.Empty(await Tracking.GetUsageAsync(day0.AddDays(10), day0.AddDays(11)));
    }

    [Fact]
    public async Task GetSignals_by_ids()
    {
        await Apply(T(0), started: [Start(Sig("a1"), SpanKind.Present, T(0)), Start(Sig("a2"), SpanKind.Present, T(0)), Start(Sig("a3"), SpanKind.Present, T(0))]);
        var all = await Tracking.GetAllSignalsAsync();
        Assert.Equal(3, all.Count);
        var picked = await Tracking.GetSignalsAsync([all[0].Id, all[2].Id, 999_999]);
        Assert.Equal([all[0].Id, all[2].Id], picked.Select(s => s.Id));
        Assert.Empty(await Tracking.GetSignalsAsync([]));
        Assert.Null(await Tracking.FindSignalAsync(999_999));
    }

    [Fact]
    public async Task Apply_with_200_signals_is_fast()
    {
        var signals = Enumerable.Range(0, 200)
            .Select(i => Sig($"acme-item-{i}", attributes: [("host", $"h{i}.acme.test"), ("path", $@"C:\acme\{i}")]))
            .ToList();

        var first = Stopwatch.StartNew();
        await Apply(T(0), started: signals.SelectMany(s => new[] { Start(s, SpanKind.Present, T(0)), Start(s, SpanKind.Focused, T(0)) }).ToList());
        first.Stop();

        var ticks = new List<TimeSpan>();
        for (var i = 1; i <= 20; i++)
        {
            var sw = Stopwatch.StartNew();
            // Every tick: 200 attribute updates, a few stops and starts, heartbeat.
            await Apply(T(i * 2),
                updates: signals.Select(s => s with { DisplayName = s.DisplayName + i }).ToList(),
                stopped: [Stop(signals[i], SpanKind.Focused, T(i * 2))],
                started: [Start(signals[i], SpanKind.Focused, T(i * 2))]);
            sw.Stop();
            ticks.Add(sw.Elapsed);
        }

        Assert.Equal(200, (await Tracking.GetAllSignalsAsync()).Count);
        Assert.Equal(400, Scalar("SELECT COUNT(*) FROM span WHERE is_open = 1"));

        var median = ticks.Order().ElementAt(ticks.Count / 2);
        output.WriteLine($"first apply (400 starts) {first.Elapsed.TotalMilliseconds:F1} ms, median tick (200 updates) {median.TotalMilliseconds:F1} ms");
        Assert.True(first.Elapsed < TimeSpan.FromMilliseconds(1000), $"first apply took {first.Elapsed.TotalMilliseconds} ms");
        Assert.True(median < TimeSpan.FromMilliseconds(250), $"median apply took {median.TotalMilliseconds} ms");
    }

    [Fact]
    public async Task Concurrent_reads_during_writes_do_not_fail()
    {
        var signals = Enumerable.Range(0, 50).Select(i => Sig($"acme-{i}")).ToList();
        await Apply(T(0), started: signals.Select(s => Start(s, SpanKind.Present, T(0))).ToList());

        // The overlap must not depend on how fast the machine schedules the tasks: the reader is known to be
        // running before the first write, and the writers keep writing until reads have completed among their
        // writes (or give up after a bounded number of writes, which then fails the test).
        const int minWrites = 25;
        const int maxWrites = 2000;
        const int readsDuringWrites = 3;
        using var cts = new CancellationTokenSource();
        var reads = new System.Runtime.CompilerServices.StrongBox<int>();
        var readerRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                await Tracking.GetSpansAsync(T(-1), T(1000));
                await Tracking.GetUsageAsync(T(-1), T(1000));
                Interlocked.Increment(ref reads.Value);
                readerRunning.TrySetResult();
            }
        });
        await readerRunning.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var readsBefore = Volatile.Read(ref reads.Value);

        var writers = Enumerable.Range(1, 4).Select(w => Task.Run(async () =>
        {
            for (var i = 1; i <= maxWrites; i++)
            {
                if (i > minWrites && Volatile.Read(ref reads.Value) >= readsBefore + readsDuringWrites)
                {
                    break;
                }

                await Apply(T(i * 2), updates: [signals[(w * i) % signals.Count]]);
            }
        })).ToList();
        await Task.WhenAll(writers);
        await cts.CancelAsync();

        // Awaiting the reader rethrows a read that failed.
        await reader;
        Assert.True(Volatile.Read(ref reads.Value) >= readsBefore + readsDuringWrites, "No read completed while the writers were writing.");
        Assert.Equal(50, Scalar("SELECT COUNT(*) FROM span WHERE is_open = 1"));
    }
}

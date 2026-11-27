using System.Collections.Frozen;
using WorkTrace.Core.Model;
using WorkTrace.Core.Tracking;

namespace WorkTrace.Core.Tests.Tracking;

public sealed class SpanTrackerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 2, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(30);

    private const nint EditorWindow = 100;
    private const nint BrowserWindow = 200;

    private static DateTimeOffset S(double seconds) => T0 + TimeSpan.FromSeconds(seconds);

    private static NormalizedSignal Sig(
        string key, nint window = EditorWindow, bool activeInWindow = true, SignalSource source = SignalSource.Window,
        string? display = null, PrivacyClass privacy = PrivacyClass.Business, Dictionary<string, string>? attrs = null) => new()
        {
            Identity = new SignalKey(source, "notepad", key),
            DisplayName = display ?? key,
            Privacy = privacy,
            WindowHandle = window,
            IsActiveInWindow = activeInWindow,
            Attributes = (attrs ?? []).ToFrozenDictionary(StringComparer.Ordinal),
        };

    private static Snapshot Snap(double seconds, nint foreground, params NormalizedSignal[] signals) =>
        new(S(seconds), foreground, SessionState.Active, signals);

    private static Snapshot Snap(double seconds, nint foreground, SessionState state, params NormalizedSignal[] signals) =>
        new(S(seconds), foreground, state, signals);

    /// <summary>Started spans ordered by key, then kind (Present before Focused).</summary>
    private static List<(string Key, SpanKind Kind)> Started(SpanDelta d) =>
        d.Started.Select(s => (s.Signal.Identity.Key, s.Kind)).Order().ToList();

    private static List<(string Key, SpanKind Kind)> Stopped(SpanDelta d) =>
        d.Stopped.Select(s => (s.Identity.Key, s.Kind)).Order().ToList();

    [Fact]
    public void FirstSnapshot_StartsPresentForEverySignal_AndFocusedForTheFocusedOne()
    {
        var tracker = new SpanTracker(MaxGap);
        var d = tracker.Apply(Snap(0, EditorWindow, Sig("acme.txt"), Sig("globex-tab", BrowserWindow)));

        Assert.Equal(
            [("acme.txt", SpanKind.Present), ("acme.txt", SpanKind.Focused), ("globex-tab", SpanKind.Present)],
            Started(d));
        Assert.All(d.Started, s => Assert.Equal(S(0), s.StartUtc));
        Assert.Empty(d.Stopped);
        Assert.False(d.Discontinuity);
        Assert.Equal(S(0), d.AtUtc);
        Assert.Equal(SessionState.Active, d.State);
    }

    [Fact]
    public void FocusRequiresNonZeroHandle_MatchingForeground_AndActiveInWindow()
    {
        var tracker = new SpanTracker(MaxGap);
        var d = tracker.Apply(Snap(
            0,
            BrowserWindow,
            Sig("active-tab", BrowserWindow),
            Sig("other-tab", BrowserWindow, activeInWindow: false),
            Sig("vpn", window: 0, source: SignalSource.Vpn)));

        Assert.Contains(("active-tab", SpanKind.Focused), Started(d));
        Assert.DoesNotContain(("other-tab", SpanKind.Focused), Started(d));
        Assert.DoesNotContain(("vpn", SpanKind.Focused), Started(d));
        Assert.Contains(("vpn", SpanKind.Present), Started(d));

        var none = new SpanTracker(MaxGap).Apply(Snap(0, 0, Sig("unwindowed", window: 0)));
        Assert.DoesNotContain(none.Started, s => s.Kind == SpanKind.Focused);
    }

    [Fact]
    public void Spans_StartAndStopAtSnapshotTimes_SoTheyTile()
    {
        var tracker = new SpanTracker(MaxGap);
        tracker.Apply(Snap(0, EditorWindow, Sig("acme.txt"), Sig("globex-tab", BrowserWindow)));
        var quiet = tracker.Apply(Snap(2, EditorWindow, Sig("acme.txt"), Sig("globex-tab", BrowserWindow)));
        var switched = tracker.Apply(Snap(4, BrowserWindow, Sig("acme.txt"), Sig("globex-tab", BrowserWindow)));
        var closed = tracker.Apply(Snap(6, BrowserWindow, Sig("globex-tab", BrowserWindow)));

        Assert.True(quiet.IsEmpty);
        Assert.Equal(S(2), quiet.AtUtc);

        Assert.Equal([("acme.txt", SpanKind.Focused)], Stopped(switched));
        Assert.Equal([("globex-tab", SpanKind.Focused)], Started(switched));
        Assert.Equal(S(4), switched.Stopped.Single().EndUtc);
        Assert.Equal(S(4), switched.Started.Single().StartUtc);

        Assert.Equal([("acme.txt", SpanKind.Present)], Stopped(closed));
        Assert.Equal(S(6), closed.Stopped.Single().EndUtc);
    }

    [Fact]
    public void DuplicateIdentities_ShareOneSpanPerKind_FocusedIfAnyIs()
    {
        var tracker = new SpanTracker(MaxGap);
        var d = tracker.Apply(Snap(
            0,
            BrowserWindow,
            Sig("acme-portal", EditorWindow),
            Sig("acme-portal", BrowserWindow)));

        Assert.Equal(2, d.Started.Count);
        var focused = Assert.Single(d.Started, s => s.Kind == SpanKind.Focused);
        Assert.Equal(BrowserWindow, focused.Signal.WindowHandle);

        // The duplicate that was focused disappears; the other copy keeps the present span.
        var next = tracker.Apply(Snap(2, BrowserWindow, Sig("acme-portal", EditorWindow)));
        Assert.Equal([("acme-portal", SpanKind.Focused)], Stopped(next));
        Assert.Empty(next.Started);
    }

    [Theory]
    [InlineData(SessionState.Active, true)]
    [InlineData(SessionState.Idle, true)]
    [InlineData(SessionState.Locked, false)]
    [InlineData(SessionState.Suspended, false)]
    public void FocusedSpans_ExistOnlyInActiveAndIdle(SessionState state, bool focused)
    {
        var tracker = new SpanTracker(MaxGap);
        tracker.Apply(Snap(0, EditorWindow, Sig("acme.txt")));
        var d = tracker.Apply(Snap(2, EditorWindow, state, Sig("acme.txt")));

        Assert.Equal(state, d.State);
        Assert.Empty(d.Started);
        List<(string, SpanKind)> expected = focused ? [] : [("acme.txt", SpanKind.Focused)];
        Assert.Equal(expected, Stopped(d));

        var back = tracker.Apply(Snap(4, EditorWindow, Sig("acme.txt")));
        Assert.Equal(expected, Started(back));
    }

    [Fact]
    public void Paused_StopsEverything_AndStartsNothing()
    {
        var tracker = new SpanTracker(MaxGap);
        tracker.Apply(Snap(0, EditorWindow, Sig("acme.txt"), Sig("globex-tab", BrowserWindow)));

        var paused = tracker.Apply(Snap(2, EditorWindow, SessionState.Paused, Sig("acme.txt"), Sig("initech.txt")));
        Assert.Equal(
            [("acme.txt", SpanKind.Present), ("acme.txt", SpanKind.Focused), ("globex-tab", SpanKind.Present)],
            Stopped(paused));
        Assert.Empty(paused.Started);
        Assert.Equal(SessionState.Paused, paused.State);

        var still = tracker.Apply(Snap(4, EditorWindow, SessionState.Paused, Sig("acme.txt")));
        Assert.True(still.IsEmpty);

        var resumed = tracker.Apply(Snap(6, EditorWindow, Sig("acme.txt")));
        Assert.Equal([("acme.txt", SpanKind.Present), ("acme.txt", SpanKind.Focused)], Started(resumed));
        Assert.Equal(S(6), resumed.Started[0].StartUtc);
    }

    [Fact]
    public void GapLongerThanTheMaximum_IsADiscontinuity()
    {
        var tracker = new SpanTracker(MaxGap);
        tracker.Apply(Snap(0, EditorWindow, Sig("acme.txt")));
        tracker.Apply(Snap(2, EditorWindow, Sig("acme.txt")));

        var d = tracker.Apply(Snap(2 + 31, EditorWindow, Sig("acme.txt")));

        Assert.True(d.Discontinuity);
        Assert.Equal([("acme.txt", SpanKind.Present), ("acme.txt", SpanKind.Focused)], Stopped(d));
        Assert.All(d.Stopped, s => Assert.Equal(S(2), s.EndUtc));
        Assert.Equal([("acme.txt", SpanKind.Present), ("acme.txt", SpanKind.Focused)], Started(d));
        Assert.All(d.Started, s => Assert.Equal(S(33), s.StartUtc));
        Assert.Equal(S(33), d.AtUtc);
    }

    [Fact]
    public void GapOfExactlyTheMaximum_IsNotADiscontinuity()
    {
        var tracker = new SpanTracker(MaxGap);
        tracker.Apply(Snap(0, EditorWindow, Sig("acme.txt")));

        var d = tracker.Apply(Snap(30, EditorWindow, Sig("acme.txt")));

        Assert.False(d.Discontinuity);
        Assert.True(d.IsEmpty);
    }

    [Fact]
    public void TimeGoingBackwards_IsADiscontinuity()
    {
        var tracker = new SpanTracker(MaxGap);
        tracker.Apply(Snap(10, EditorWindow, Sig("acme.txt")));

        var d = tracker.Apply(Snap(5, BrowserWindow, Sig("globex-tab", BrowserWindow)));

        Assert.True(d.Discontinuity);
        Assert.All(d.Stopped, s => Assert.Equal(S(10), s.EndUtc));
        Assert.Equal([("acme.txt", SpanKind.Present), ("acme.txt", SpanKind.Focused)], Stopped(d));
        Assert.Equal([("globex-tab", SpanKind.Present), ("globex-tab", SpanKind.Focused)], Started(d));
        Assert.All(d.Started, s => Assert.Equal(S(5), s.StartUtc));
    }

    [Fact]
    public void ChangedDisplayNamePrivacyOrAttributes_AreReported()
    {
        var tracker = new SpanTracker(MaxGap);
        var attrs = new Dictionary<string, string> { [AttrKeys.Host] = "srv-acme-01" };
        tracker.Apply(Snap(0, EditorWindow, Sig("acme.txt", attrs: attrs), Sig("globex-tab", BrowserWindow)));

        var same = tracker.Apply(Snap(2, EditorWindow, Sig("acme.txt", attrs: new(attrs)), Sig("globex-tab", BrowserWindow)));
        Assert.True(same.IsEmpty);

        var renamed = tracker.Apply(Snap(4, EditorWindow, Sig("acme.txt", display: "acme.txt *", attrs: attrs), Sig("globex-tab", BrowserWindow)));
        Assert.Equal("acme.txt *", Assert.Single(renamed.AttributeUpdates).DisplayName);
        Assert.Empty(renamed.Started);
        Assert.Empty(renamed.Stopped);

        var retagged = tracker.Apply(Snap(
            6, EditorWindow,
            Sig("acme.txt", display: "acme.txt *", attrs: new() { [AttrKeys.Host] = "srv-acme-02" }),
            Sig("globex-tab", BrowserWindow, privacy: PrivacyClass.Ignored)));
        Assert.Equal(["acme.txt", "globex-tab"], retagged.AttributeUpdates.Select(s => s.Identity.Key).Order());

        var unchanged = tracker.Apply(Snap(
            8, EditorWindow,
            Sig("acme.txt", display: "acme.txt *", attrs: new() { [AttrKeys.Host] = "srv-acme-02" }),
            Sig("globex-tab", BrowserWindow, privacy: PrivacyClass.Ignored)));
        Assert.True(unchanged.IsEmpty);
    }

    [Fact]
    public void ReappearingSignal_StartsFreshWithoutAnAttributeUpdate()
    {
        var tracker = new SpanTracker(MaxGap);
        tracker.Apply(Snap(0, EditorWindow, Sig("acme.txt")));
        tracker.Apply(Snap(2, EditorWindow));

        var back = tracker.Apply(Snap(4, EditorWindow, Sig("acme.txt", display: "renamed")));

        Assert.Empty(back.AttributeUpdates);
        Assert.All(back.Started, s => Assert.Equal("renamed", s.Signal.DisplayName));
    }

    [Fact]
    public void Stop_StopsEveryOpenSpanAtTheGivenTime()
    {
        var tracker = new SpanTracker(MaxGap);
        tracker.Apply(Snap(0, EditorWindow, Sig("acme.txt"), Sig("globex-tab", BrowserWindow)));
        tracker.Apply(Snap(2, EditorWindow, SessionState.Idle, Sig("acme.txt"), Sig("globex-tab", BrowserWindow)));

        var d = tracker.Stop(S(3));

        Assert.Equal(
            [("acme.txt", SpanKind.Present), ("acme.txt", SpanKind.Focused), ("globex-tab", SpanKind.Present)],
            Stopped(d));
        Assert.All(d.Stopped, s => Assert.Equal(S(3), s.EndUtc));
        Assert.Empty(d.Started);
        Assert.False(d.Discontinuity);
        Assert.Equal(SessionState.Idle, d.State);
        Assert.Equal(S(3), d.AtUtc);

        Assert.True(tracker.Stop(S(4)).Stopped.Count == 0);
    }

    [Fact]
    public void Stop_LongAfterTheLastSnapshot_StopsAtTheLastSnapshot()
    {
        var tracker = new SpanTracker(MaxGap);
        tracker.Apply(Snap(0, EditorWindow, Sig("acme.txt")));

        var d = tracker.Stop(S(600));

        Assert.True(d.Discontinuity);
        Assert.All(d.Stopped, s => Assert.Equal(S(0), s.EndUtc));
    }

    [Fact]
    public void ApplyAfterStop_StartsNewSpans()
    {
        var tracker = new SpanTracker(MaxGap);
        tracker.Apply(Snap(0, EditorWindow, Sig("acme.txt")));
        tracker.Stop(S(1));

        var d = tracker.Apply(Snap(2, EditorWindow, Sig("acme.txt")));

        Assert.Equal([("acme.txt", SpanKind.Present), ("acme.txt", SpanKind.Focused)], Started(d));
        Assert.Empty(d.Stopped);
    }

    [Fact]
    public void Stop_BeforeAnySnapshot_IsEmpty()
    {
        var d = new SpanTracker(MaxGap).Stop(S(0));

        Assert.True(d.IsEmpty);
        Assert.False(d.Discontinuity);
    }

    [Fact]
    public void LongRun_NeverLeavesTwoOpenSpansPerSignalAndKind()
    {
        var random = new Random(7);
        var tracker = new SpanTracker(MaxGap);
        var open = new HashSet<(SignalKey, SpanKind)>();
        var t = 0.0;
        for (var i = 0; i < 2000; i++)
        {
            t += random.Next(10) == 0 ? random.Next(-5, 120) : 2;
            var signals = Enumerable.Range(0, random.Next(0, 6))
                .Select(n => Sig($"doc-{random.Next(8)}", window: random.Next(1, 4), activeInWindow: random.Next(3) > 0))
                .ToArray();
            var state = (SessionState)random.Next(1, 6);
            var d = tracker.Apply(new Snapshot(S(t), random.Next(0, 4), state, signals));

            foreach (var stop in d.Stopped)
            {
                Assert.True(open.Remove((stop.Identity, stop.Kind)), "stopped a span that was not open");
            }

            foreach (var start in d.Started)
            {
                Assert.True(open.Add((start.Signal.Identity, start.Kind)), "started a span that was already open");
            }

            if (state == SessionState.Paused)
            {
                Assert.Empty(open);
            }

            var expectedPresent = state == SessionState.Paused ? 0 : signals.Select(s => s.Identity).Distinct().Count();
            Assert.Equal(expectedPresent, open.Count(o => o.Item2 == SpanKind.Present));
            if (state is not (SessionState.Active or SessionState.Idle))
            {
                Assert.DoesNotContain(open, o => o.Item2 == SpanKind.Focused);
            }
        }
    }
}

using WorkTrace.Core.Model;
using static WorkTrace.Core.Tests.Allocation.Scenario;

namespace WorkTrace.Core.Tests.Allocation;

public sealed class SpecificityTests
{
    private const int P = 9;

    [Fact]
    public void RdpSignal_BeatsTheWindowSignalOfTheSameWindow()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2, SignalSource.Rdp).Assign(2, Globex)
            .Active(0, 60).Focus(1, 0, 60).Focus(2, 0, 60)
            .Run(0, 60);

        Assert.Equal(Globex, o.Fg(30).TopicId);
    }

    [Fact]
    public void PrivateDecisionOnAMoreSpecificSignal_BeatsATopicOnALessSpecificOne()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2, SignalSource.BrowserTab).AssignPrivate(2)
            .Active(0, 60).FocusOnly(1, 0, 60).FocusOnly(2, 0, 60)
            .Run(0, 60);

        var slice = Assert.Single(o.Slices);
        Assert.Equal(AllocationBucket.Private, slice.Bucket);
        Assert.True(slice.IsForeground);
    }

    [Fact]
    public void UnassignedMoreSpecificSignal_IsSkipped()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2, SignalSource.Ssh)
            .Active(0, 60).FocusOnly(1, 0, 60).FocusOnly(2, 0, 60)
            .Run(0, 60);

        Assert.Equal(Acme, Assert.Single(o.Slices).TopicId);
    }

    [Fact]
    public void AllFocusedSignalsUnassigned_ForegroundIsUnassigned()
    {
        var o = new Scenario()
            .Signal(1).Signal(2, SignalSource.TerminalTab)
            .Active(0, 60).FocusOnly(1, 0, 60).FocusOnly(2, 0, 60)
            .Run(0, 60);

        var slice = Assert.Single(o.Slices);
        Assert.Equal(AllocationBucket.Unassigned, slice.Bucket);
        Assert.True(slice.IsForeground);
    }

    [Fact]
    public void ContextOnlySources_NeverCount()
    {
        var o = new Scenario()
            .Signal(1)
            .Signal(2, SignalSource.Vpn).Assign(2, Acme)
            .Signal(3, SignalSource.SmbShare).Assign(3, Globex)
            .Active(0, 60)
            .Focus(1, 0, 60).Focus(2, 0, 60).Focus(3, 0, 60)
            .Run(0, 60);

        var slice = Assert.Single(o.Slices);
        Assert.Equal(AllocationBucket.Unassigned, slice.Bucket);
        Assert.Equal(1.0, slice.WeightedShare);
    }

    [Fact]
    public void SpecificityChangesMidSpan_WhenTheMoreSpecificFocusEnds()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2, SignalSource.OfficeDoc).Assign(2, Globex)
            .Active(0, 60).FocusOnly(1, 0, 60).FocusOnly(2, 10, 20)
            .Run(0, 60);

        Assert.Equal(Acme, o.Fg(5).TopicId);
        Assert.Equal(Globex, o.Fg(15).TopicId);
        Assert.Equal(Acme, o.Fg(25).TopicId);
        Assert.Equal(50, o.Minutes(Acme), P);
    }
}

public sealed class ScopedAssignmentTests
{
    private const int P = 9;

    [Fact]
    public void ScopedAssignment_SwitchesTheThreadMidSpan()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme).Assign(1, Globex, from: 20, to: 40)
            .Active(0, 60).Focus(1, 0, 60)
            .Run(0, 60);

        Assert.Equal(Acme, o.Fg(10).TopicId);
        Assert.Equal(Globex, o.Fg(30).TopicId);
        Assert.Equal(Acme, o.Fg(50).TopicId);
        // While the window resolves to Globex, Acme has no present signal and is not background.
        Assert.Single(o.At(30));
        Assert.Equal(40, o.Minutes(Acme), P);
        Assert.Equal(20, o.Minutes(Globex), P);
    }

    [Fact]
    public void OpenEndedScopedAssignment_AppliesFromItsStart()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme).Assign(1, Globex, from: 45)
            .Active(0, 60).Focus(1, 0, 60)
            .Run(0, 60);

        Assert.Equal(45, o.Minutes(Acme), P);
        Assert.Equal(15, o.Minutes(Globex), P);
    }

    [Fact]
    public void ScopedAssignmentWithoutUnscopedOne_IsUnassignedOutsideItsScope()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Globex, from: 10, to: 20)
            .Active(0, 60).Focus(1, 0, 60)
            .Run(0, 60);

        Assert.Equal(10, o.Minutes(Globex), P);
        Assert.Equal(50, o.Minutes(Outcome.Unassigned), P);
    }

    [Fact]
    public void ScopedTouchEnd_StartsTheDecayOfTheEarlierTopic()
    {
        // Window resolves to Acme until 20 and to Globex afterwards; a second Acme window stays open.
        var o = new Scenario()
            .Signal(1).Assign(1, Acme).Assign(1, Globex, from: 20)
            .Signal(2).Assign(2, Acme)
            .Active(0, 60).Focus(1, 0, 60).Present(2, 0, 60)
            .Run(0, 60);

        var background = Assert.Single(o.Slices, s => s.TopicId == Acme && !s.IsForeground);
        Assert.Equal((At(20), At(35)), (background.StartUtc, background.EndUtc));
    }
}

public sealed class ClippingTests
{
    private const int P = 9;

    private static Scenario WithLookback() => new Scenario()
        .Signal(1).Assign(1, Acme)
        .Signal(2).Assign(2, Globex)
        .Active(-30, 90)
        .Present(1, -30, 90).FocusOnly(1, -20, -5)
        .Focus(2, -5, 90);

    [Fact]
    public void TouchBeforeTheRange_KeepsTheTopicInTheBackgroundAtTheStart()
    {
        var o = WithLookback().Run(0, 60);

        var background = Assert.Single(o.Slices, s => s.TopicId == Acme);
        Assert.Equal((At(0), At(10)), (background.StartUtc, background.EndUtc));
        Assert.Equal(0.7, o.SliceAt(5, Globex)!.WeightedShare, P);
        Assert.Equal(At(0), o.Slices.Min(s => s.StartUtc));
    }

    [Fact]
    public void OutputIsClippedAtTheEnd()
    {
        var o = WithLookback().Run(0, 30);

        Assert.Equal(At(30), o.Slices.Max(s => s.EndUtc));
        Assert.Equal(27, o.Minutes(Globex), P);
    }

    [Fact]
    public void SplittingTheRange_GivesTheSameTotals()
    {
        var s = WithLookback().Pin(Initech, -10, 50).Manual(1, Umbrella, 25, 70);
        var whole = s.Run(-30, 90);
        var left = s.Run(-30, 33.3);
        var right = s.Run(33.3, 90);

        foreach (var topic in new[] { Acme, Globex, Initech, Umbrella })
        {
            foreach (var mode in Enum.GetValues<AllocationMode>())
            {
                Assert.Equal(whole.Minutes(topic, mode), left.Minutes(topic, mode) + right.Minutes(topic, mode), 6);
            }
        }
    }

    [Fact]
    public void EmptyOrReversedRange_GivesNothing()
    {
        var s = WithLookback();
        Assert.Empty(s.Run(10, 10).Slices);
        var reversed = new WorkTrace.Core.Allocation.AllocationEngine().Allocate(s.Input(20, 10));
        Assert.Empty(reversed.Slices);
        Assert.Empty(reversed.Gaps);
    }
}

public sealed class GapTests
{
    [Fact]
    public void AdjacentIdleAndLockedPeriods_MergeIntoOneGap_WithTheMajorityReason()
    {
        var o = new Scenario()
            .State(SessionState.Idle, 0, 3).State(SessionState.Locked, 3, 20)
            .Run(0, 30);

        Assert.Equal([new GapSlice(At(0), At(20), GapReason.Locked)], o.Result.Gaps);
    }

    [Fact]
    public void ReasonIsTheStateCoveringMostOfTheGap()
    {
        var o = new Scenario()
            .State(SessionState.Idle, 0, 12).State(SessionState.Locked, 12, 20).State(SessionState.Suspended, 20, 25)
            .Run(0, 30);

        Assert.Equal(GapReason.Idle, Assert.Single(o.Result.Gaps).Reason);
    }

    [Theory]
    [InlineData(4.99, false)]
    [InlineData(5, true)]
    public void GapsShorterThanMinGapMinutes_AreNotReported(double minutes, bool reported)
    {
        var o = new Scenario().Active(0, 10).State(SessionState.Idle, 10, 10 + minutes).Active(10 + minutes, 30).Run(0, 30);

        Assert.Equal(reported, o.Result.Gaps.Count == 1);
    }

    [Fact]
    public void BreakEntry_SplitsTheGap()
    {
        var o = new Scenario().State(SessionState.Locked, 0, 60).Manual(1, null, 20, 30).Run(0, 60);

        Assert.Equal(
            [new GapSlice(At(0), At(20), GapReason.Locked), new GapSlice(At(30), At(60), GapReason.Locked)],
            o.Result.Gaps);
    }

    [Fact]
    public void PinInIdle_MeansTheTimeAccrued_SoItIsNotAGap()
    {
        var o = new Scenario().State(SessionState.Idle, 0, 60).Pin(Acme, 0, 30).Run(0, 60);

        Assert.Equal([new GapSlice(At(30), At(60), GapReason.Idle)], o.Result.Gaps);
    }

    [Fact]
    public void PausedOrUntrackedTime_SeparatesGaps()
    {
        var o = new Scenario()
            .State(SessionState.Locked, 0, 10).State(SessionState.Paused, 10, 20).State(SessionState.Locked, 20, 30)
            .State(SessionState.Locked, 35, 45)
            .Run(0, 60);

        Assert.Equal(
            [
                new GapSlice(At(0), At(10), GapReason.Locked),
                new GapSlice(At(20), At(30), GapReason.Locked),
                new GapSlice(At(35), At(45), GapReason.Locked),
            ],
            o.Result.Gaps);
    }

    [Fact]
    public void GapsAreClippedToTheRange()
    {
        var o = new Scenario().State(SessionState.Locked, -60, 120).Run(0, 60);

        Assert.Equal([new GapSlice(At(0), At(60), GapReason.Locked)], o.Result.Gaps);
    }
}

public sealed class OverlapTests
{
    private static Scenario ManualOverComputer(double otherFrom, double otherTo) => new Scenario()
        .Signal(1).Assign(1, Acme)
        .Signal(2).Assign(2, Globex)
        .Active(0, 60)
        .FocusOnly(1, 0, otherFrom).FocusOnly(2, otherFrom, otherTo).FocusOnly(1, otherTo, 60)
        .Manual(5, Acme, 0, 60);

    [Fact]
    public void ForegroundOnAnotherThread_ShorterThan60Seconds_IsNotReported()
    {
        Assert.Empty(ManualOverComputer(10, 10 + Sec(59)).Run(0, 60).Result.Overlaps);
    }

    [Fact]
    public void ForegroundOnAnotherThread_ForAtLeast60Seconds_IsReported()
    {
        var o = ManualOverComputer(10, 11).Run(0, 60);

        Assert.Equal([new OverlapWarning(5, At(10), At(11))], o.Result.Overlaps);
    }

    [Fact]
    public void ForegroundOnAnotherManualTopic_IsNotAnOverlap()
    {
        var o = ManualOverComputer(10, 30).Manual(6, Globex, 0, 60).Run(0, 60);

        Assert.Empty(o.Result.Overlaps);
    }

    [Fact]
    public void OverlapsAreOnlyReportedInActiveState()
    {
        var o = new Scenario()
            .Signal(2).Assign(2, Globex)
            .State(SessionState.Idle, 0, 60).Focus(2, 0, 60)
            .Manual(5, Acme, 0, 60)
            .Run(0, 60);

        Assert.Empty(o.Result.Overlaps);
    }

    [Fact]
    public void SeparatePeriods_AreReportedSeparately_AndClipped()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2).Assign(2, Globex)
            .Active(-10, 60)
            .FocusOnly(2, -10, 5).FocusOnly(1, 5, 20).FocusOnly(2, 20, 30).FocusOnly(1, 30, 60)
            .Manual(5, Acme, -10, 60)
            .Run(0, 60);

        Assert.Equal(
            [new OverlapWarning(5, At(0), At(5)), new OverlapWarning(5, At(20), At(30))],
            o.Result.Overlaps);
    }
}

public sealed class SliceMergingTests
{
    [Fact]
    public void AdjacentIdenticalSlices_AreMerged()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2).Assign(2, Acme)
            .Active(0, 30).Active(30, 60)
            .Focus(1, 0, 20).Focus(1, 20, 40).Focus(2, 40, 60)
            .Run(0, 60);

        var slice = Assert.Single(o.Slices);
        Assert.Equal((At(0), At(60)), (slice.StartUtc, slice.EndUtc));
    }

    [Fact]
    public void ChangedShares_SplitSlices()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Active(0, 60).Focus(1, 0, 60)
            .Pin(Globex, 20, 40)
            .Run(0, 60);

        var acme = o.Slices.Where(s => s.TopicId == Acme).ToList();
        Assert.Equal(3, acme.Count);
        Assert.Equal([1.0, 0.7, 1.0], acme.Select(s => Math.Round(s.WeightedShare, 9)));
    }

    [Fact]
    public void ChangedFlags_SplitSlices()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Active(0, 60).Focus(1, 0, 60)
            .Manual(1, Acme, 20, 40)
            .Run(0, 60);

        Assert.Equal([false, true, false], o.Slices.Select(s => s.IsManual));
    }
}

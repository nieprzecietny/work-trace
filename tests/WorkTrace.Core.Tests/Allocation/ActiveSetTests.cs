using WorkTrace.Core.Model;
using static WorkTrace.Core.Tests.Allocation.Scenario;

namespace WorkTrace.Core.Tests.Allocation;

/// <summary>The "who is active" table of design section 4, row by row.</summary>
public sealed class ActiveSetTests
{
    private const int P = 9;

    [Fact]
    public void ActiveWithForegroundOnly_GivesTheWholeIntervalToTheForeground()
    {
        var o = new Scenario().Signal(1).Assign(1, Acme).Active(0, 60).Focus(1, 0, 60).Run(0, 60);

        var slice = Assert.Single(o.Slices);
        Assert.Equal(At(0), slice.StartUtc);
        Assert.Equal(At(60), slice.EndUtc);
        Assert.True(slice.IsForeground);
        Assert.False(slice.IsManual);
        Assert.Equal(1.0, slice.WeightedShare);
        Assert.Equal(1.0, slice.ForegroundOnlyShare);
    }

    [Fact]
    public void ManualInActive_ManualIsForeground_ComputerForegroundBecomesBackground()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Active(0, 60).Focus(1, 0, 60)
            .Manual(10, Globex, 0, 60)
            .Run(0, 60);

        var manual = o.SliceAt(30, Globex)!;
        Assert.True(manual.IsManual);
        Assert.True(manual.IsForeground);
        Assert.Equal(0.7, manual.WeightedShare, P);

        var computer = o.SliceAt(30, Acme)!;
        Assert.False(computer.IsForeground);
        Assert.False(computer.IsManual);
        Assert.Equal(0.3, computer.WeightedShare, P);
        Assert.Equal(0.0, computer.ForegroundOnlyShare);

        Assert.Equal(42, o.Minutes(Globex), P);
        Assert.Equal(18, o.Minutes(Acme), P);
    }

    [Fact]
    public void ManualInActive_BackgroundIsComputerForegroundPlusDecayedTopicsPlusPins()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2).Assign(2, Globex)
            .Active(0, 60)
            .Present(1, 0, 60).FocusOnly(1, 0, 10)
            .Focus(2, 10, 60)
            .Pin(Umbrella, 0, 60)
            .Manual(10, Initech, 20, 30)
            .Run(0, 60);

        var at = o.At(22);
        Assert.Equal(4, at.Count);
        Assert.Equal(0.7, o.SliceAt(22, Initech)!.WeightedShare, P);
        Assert.True(o.SliceAt(22, Initech)!.IsManual);
        foreach (var topic in new[] { Acme, Globex, Umbrella })
        {
            var s = o.SliceAt(22, topic)!;
            Assert.False(s.IsForeground);
            Assert.Equal(0.1, s.WeightedShare, P);
            Assert.Equal(0.25, s.EqualShare, P);
        }
    }

    [Fact]
    public void ManualTopicThatIsAlsoBackgroundOrPinned_CountsOnceAsManualForeground()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2).Assign(2, Globex)
            .Active(0, 60)
            .Present(1, 0, 60).FocusOnly(1, 0, 10)
            .Focus(2, 10, 60)
            .Pin(Acme, 0, 60)
            .Manual(10, Acme, 12, 20)
            .Run(0, 60);

        var at = o.At(15);
        Assert.Equal(2, at.Count);
        Assert.True(o.SliceAt(15, Acme)!.IsManual);
        Assert.Equal(0.7, o.SliceAt(15, Acme)!.WeightedShare, P);
        Assert.Equal(0.3, o.SliceAt(15, Globex)!.WeightedShare, P);
    }

    [Fact]
    public void ManualInIdle_BackgroundIsPinsOnly_NoComputerForeground()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Initech)
            .State(SessionState.Idle, 0, 60)
            .Focus(1, 0, 60) // focused spans continue in Idle but never make a computer foreground
            .Pin(Acme, 0, 60)
            .Manual(10, Globex, 0, 60)
            .Run(0, 60);

        Assert.Equal(42, o.Minutes(Globex), P);
        Assert.Equal(18, o.Minutes(Acme), P);
        Assert.Equal(0, o.Minutes(Initech), P);
    }

    [Theory]
    [InlineData(SessionState.Locked)]
    [InlineData(SessionState.Suspended)]
    [InlineData(SessionState.Paused)]
    public void ManualInLockedSuspendedOrPaused_OnlyTheManualTopicAccrues(SessionState state)
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Initech)
            .State(state, 0, 60)
            .Present(1, 0, 60)
            .Pin(Acme, 0, 60)
            .Manual(10, Globex, 0, 60)
            .Run(0, 60);

        var slice = Assert.Single(o.Slices);
        Assert.Equal(Globex, slice.TopicId);
        Assert.Equal(1.0, slice.WeightedShare);
        Assert.Equal(1.0, slice.ForegroundOnlyShare);
        Assert.True(slice.IsManual);
    }

    [Fact]
    public void ManualWithoutAnySessionStateRow_Accrues()
    {
        var o = new Scenario().Manual(10, Globex, 0, 30).Pin(Acme, 0, 30).Run(0, 60);

        var slice = Assert.Single(o.Slices);
        Assert.Equal(Globex, slice.TopicId);
        Assert.Equal(At(30), slice.EndUtc);
        Assert.Equal(30, o.Minutes(Globex), P);
        Assert.Empty(o.Result.Gaps);
    }

    [Fact]
    public void NoManualActive_PinOfTheForegroundTopicIsNotCountedTwice()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Active(0, 60).Focus(1, 0, 60).Pin(Acme, 0, 60)
            .Run(0, 60);

        var slice = Assert.Single(o.Slices);
        Assert.True(slice.IsForeground);
        Assert.Equal(1.0, slice.WeightedShare);
    }

    [Fact]
    public void NoManualActive_WithoutFocusedSignal_BackgroundSplitsTheWholeTime()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Active(0, 60)
            .Present(1, 0, 60).FocusOnly(1, 0, 10)
            .Pin(Globex, 0, 60)
            .Run(0, 60);

        Assert.DoesNotContain(o.At(15), s => s.IsForeground);
        Assert.Equal(0.5, o.SliceAt(15, Acme)!.WeightedShare, P);
        Assert.Equal(0.5, o.SliceAt(15, Globex)!.WeightedShare, P);
        Assert.Equal(0.0, o.SliceAt(15, Acme)!.ForegroundOnlyShare);
        Assert.Null(o.SliceAt(30, Acme)); // decayed at 25
        Assert.Equal(1.0, o.SliceAt(30, Globex)!.WeightedShare);
    }

    [Fact]
    public void NoManualIdle_OnlyPinsAccrue()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .State(SessionState.Idle, 0, 60)
            .Focus(1, 0, 60)
            .Pin(Globex, 0, 60)
            .Run(0, 60);

        var slice = Assert.Single(o.Slices);
        Assert.Equal(Globex, slice.TopicId);
        Assert.False(slice.IsForeground);
        Assert.Equal(1.0, slice.WeightedShare);
        Assert.Equal(1.0, slice.EqualShare);
        Assert.Equal(0.0, slice.ForegroundOnlyShare);
    }

    [Fact]
    public void NoManualIdle_WithoutPins_NothingAccruesAndItIsAGap()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .State(SessionState.Idle, 0, 60).Focus(1, 0, 60)
            .Run(0, 60);

        Assert.Empty(o.Slices);
        var gap = Assert.Single(o.Result.Gaps);
        Assert.Equal(GapReason.Idle, gap.Reason);
    }

    [Theory]
    [InlineData(SessionState.Locked, GapReason.Locked)]
    [InlineData(SessionState.Suspended, GapReason.Suspended)]
    public void NoManualLockedOrSuspended_NothingAccruesEvenWithPins_AndItIsAGap(SessionState state, GapReason reason)
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .State(state, 0, 60).Present(1, 0, 60)
            .Pin(Globex, 0, 60)
            .Run(0, 60);

        Assert.Empty(o.Slices);
        var gap = Assert.Single(o.Result.Gaps);
        Assert.Equal(new GapSlice(At(0), At(60), reason), gap);
    }

    [Fact]
    public void NoManualPaused_NothingAccrues_AndItIsNotAGap()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .State(SessionState.Paused, 0, 60).Focus(1, 0, 60)
            .Pin(Globex, 0, 60)
            .Run(0, 60);

        Assert.Empty(o.Slices);
        Assert.Empty(o.Result.Gaps);
    }

    [Fact]
    public void NoSessionStateRow_SpansAndPinsAccrueNothing_AndItIsNotAGap()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Focus(1, 0, 60)
            .Pin(Globex, 0, 60)
            .Run(0, 60);

        Assert.Empty(o.Slices);
        Assert.Empty(o.Result.Gaps);
    }
}

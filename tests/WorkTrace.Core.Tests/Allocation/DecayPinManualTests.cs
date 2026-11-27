using WorkTrace.Core.Model;
using static WorkTrace.Core.Tests.Allocation.Scenario;

namespace WorkTrace.Core.Tests.Allocation;

public sealed class DecayTests
{
    private const int P = 9;

    /// <summary>Acme touched 0-5 and open all hour; Globex is the foreground from 5 on.</summary>
    private static Scenario TouchThenSwitch() => new Scenario()
        .Signal(1).Assign(1, Acme)
        .Signal(2).Assign(2, Globex)
        .Active(0, 60)
        .Present(1, 0, 60).FocusOnly(1, 0, 5)
        .Focus(2, 5, 60);

    [Fact]
    public void Background_EndsExactlyDecayMinutesAfterTheLastTouch()
    {
        var o = TouchThenSwitch().Run(0, 60);

        var background = Assert.Single(o.Slices, s => s.TopicId == Acme && !s.IsForeground);
        Assert.Equal(At(5), background.StartUtc);
        Assert.Equal(At(20), background.EndUtc);
        Assert.Equal(0.3, background.WeightedShare, P);
        Assert.NotNull(o.SliceAt(20 - Sec(0.001), Acme));
        Assert.Null(o.SliceAt(20, Acme));
        Assert.Equal(1.0, o.SliceAt(20, Globex)!.WeightedShare);
    }

    [Fact]
    public void PerTopicDecayOverride_ReplacesTheGlobalValue()
    {
        var o = TouchThenSwitch().Topic(Acme, decayMinutes: 30).Run(0, 60);

        var background = Assert.Single(o.Slices, s => s.TopicId == Acme && !s.IsForeground);
        Assert.Equal(At(35), background.EndUtc);
    }

    [Fact]
    public void GlobalDecayComesFromSettings()
    {
        var o = TouchThenSwitch().With(s => s with { DecayMinutes = 7 }).Topic(Globex, decayMinutes: 50).Run(0, 60);

        Assert.Equal(At(12), Assert.Single(o.Slices, s => s.TopicId == Acme && !s.IsForeground).EndUtc);
    }

    [Fact]
    public void TouchShorterThanMinTouchSeconds_IsIgnored()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2).Assign(2, Globex)
            .Active(0, 60)
            .Present(1, 0, 60).FocusOnly(1, 0, Sec(2.9))
            .Focus(2, Sec(2.9), 60)
            .Run(0, 60);

        // The alt-tab pass-through is the foreground while it lasts, but never becomes background.
        var only = Assert.Single(o.Slices, s => s.TopicId == Acme);
        Assert.True(only.IsForeground);
        Assert.Equal(At(Sec(2.9)), only.EndUtc);
    }

    [Fact]
    public void TouchOfExactlyMinTouchSeconds_Counts()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2).Assign(2, Globex)
            .Active(0, 60)
            .Present(1, 0, 60).FocusOnly(1, 0, Sec(3))
            .Focus(2, Sec(3), 60)
            .Run(0, 60);

        var background = Assert.Single(o.Slices, s => s.TopicId == Acme && !s.IsForeground);
        Assert.Equal(At(Sec(3)), background.StartUtc);
        Assert.Equal(At(Sec(3) + 15), background.EndUtc);
    }

    [Fact]
    public void ShadowedSignal_IsNeverTouched()
    {
        // One focused window yields a Window signal (Acme, e.g. a wrong mined rule) and a more specific Rdp
        // signal (Globex). Only the focus winner touches: Acme never becomes background, even after the
        // focus moves on while both signals stay present.
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2, SignalSource.Rdp).Assign(2, Globex)
            .Signal(3).Assign(3, Initech)
            .Active(0, 60)
            .Present(1, 0, 60).FocusOnly(1, 0, 30)
            .Present(2, 0, 60).FocusOnly(2, 0, 30)
            .Focus(3, 30, 60)
            .Run(0, 60);

        Assert.DoesNotContain(o.Slices, s => s.TopicId == Acme);
        Assert.Equal(Globex, o.Fg(10).TopicId);
        Assert.Equal(1.0, o.Fg(10).WeightedShare);
        var background = Assert.Single(o.Slices, s => s.TopicId == Globex && !s.IsForeground);
        Assert.Equal((At(30), At(45)), (background.StartUtc, background.EndUtc));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(1.4, false)]
    public void ConsecutiveShortFocusesOfOneTopic_FormOneTouch(double seconds, bool touched)
    {
        // Two Acme windows focused back to back, then Globex: 2 s + 2 s reaches MinTouchSeconds (3 s),
        // 1.4 s + 1.4 s does not.
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2).Assign(2, Acme)
            .Signal(3).Assign(3, Globex)
            .Active(0, 60)
            .Present(1, 0, 60).FocusOnly(1, 0, Sec(seconds))
            .Present(2, 0, 60).FocusOnly(2, Sec(seconds), Sec(2 * seconds))
            .Focus(3, Sec(2 * seconds), 60)
            .Run(0, 60);

        var background = o.Slices.Where(s => s.TopicId == Acme && !s.IsForeground).ToList();
        if (touched)
        {
            var slice = Assert.Single(background);
            Assert.Equal((At(Sec(4)), At(Sec(4) + 15)), (slice.StartUtc, slice.EndUtc));
        }
        else
        {
            Assert.Empty(background);
        }
    }

    [Fact]
    public void FocusWinnerInIdle_StillProducesATouch()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2).Assign(2, Globex)
            .Active(0, 10).State(SessionState.Idle, 10, 20).Active(20, 60)
            .Present(1, 0, 60).FocusOnly(1, 10, 20)
            .Focus(2, 0, 10).Focus(2, 20, 60)
            .Run(0, 60);

        // Idle accrues nothing, but the Acme focus during it is a touch: background until 20 + 15.
        Assert.Empty(o.At(15));
        var background = Assert.Single(o.Slices, s => s.TopicId == Acme);
        Assert.Equal((At(20), At(35)), (background.StartUtc, background.EndUtc));
    }

    [Fact]
    public void ScopedAssignmentBoundary_SplitsTheWinnerPeriod()
    {
        // The window resolves to Acme for only 2 s before a scoped Globex label takes over: too short a touch.
        var o = new Scenario()
            .Signal(1).Assign(1, Acme).Assign(1, Globex, from: Sec(2))
            .Signal(2).Assign(2, Acme)
            .Active(0, 60)
            .Focus(1, 0, 60).Present(2, 0, 60)
            .Run(0, 60);

        Assert.DoesNotContain(o.Slices, s => s.TopicId == Acme && !s.IsForeground);
        Assert.Equal(At(Sec(2)), Assert.Single(o.Slices, s => s.TopicId == Acme).EndUtc);
    }

    [Fact]
    public void Background_EndsWhenTheWindowCloses()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2).Assign(2, Globex)
            .Active(0, 60)
            .Present(1, 0, 8).FocusOnly(1, 0, 5)
            .Focus(2, 5, 60)
            .Run(0, 60);

        var background = Assert.Single(o.Slices, s => s.TopicId == Acme && !s.IsForeground);
        Assert.Equal(At(5), background.StartUtc);
        Assert.Equal(At(8), background.EndUtc);
    }

    [Fact]
    public void PresenceOfAnotherSignalOfTheSameTopic_KeepsTheTopicInTheBackground()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(3).Assign(3, Acme)
            .Signal(2).Assign(2, Globex)
            .Active(0, 60)
            .Present(1, 0, 5).FocusOnly(1, 0, 5)
            .Present(3, 0, 60)
            .Focus(2, 5, 60)
            .Run(0, 60);

        Assert.Equal(At(20), Assert.Single(o.Slices, s => s.TopicId == Acme && !s.IsForeground).EndUtc);
    }

    [Fact]
    public void BackgroundNeedsActiveState()
    {
        var o = TouchThenSwitch().Run(0, 60);
        var idle = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Active(0, 5).State(SessionState.Idle, 5, 60)
            .Present(1, 0, 60).FocusOnly(1, 0, 5)
            .Run(0, 60);

        Assert.Contains(o.Slices, s => s.TopicId == Acme && !s.IsForeground);
        Assert.Equal(At(5), Assert.Single(idle.Slices).EndUtc);
    }
}

public sealed class PinTests
{
    private const int P = 9;

    [Fact]
    public void PinInActive_IsBackground()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Active(0, 60).Focus(1, 0, 60)
            .Pin(Globex, 10, 40)
            .Run(0, 60);

        var pin = Assert.Single(o.Slices, s => s.TopicId == Globex);
        Assert.Equal((At(10), At(40)), (pin.StartUtc, pin.EndUtc));
        Assert.Equal(0.3, pin.WeightedShare, P);
        Assert.Equal(51, o.Minutes(Acme), P);
    }

    [Fact]
    public void PinInIdle_TakesTheWholeTime()
    {
        var o = new Scenario().State(SessionState.Idle, 0, 60).Pin(Globex, 0, 30).Run(0, 60);

        Assert.Equal(30, o.Minutes(Globex), P);
        Assert.Equal(30, o.Minutes(Globex, AllocationMode.Equal), P);
        Assert.Equal(0, o.Minutes(Globex, AllocationMode.ForegroundOnly), P);
    }

    [Fact]
    public void OpenPin_IsCappedByPinMaxMinutes()
    {
        var o = new Scenario().State(SessionState.Idle, 0, 300).Pin(Acme, 0).Run(0, 300, now: 300);

        Assert.Equal(At(120), Assert.Single(o.Slices).EndUtc);
    }

    [Fact]
    public void OpenPin_IsCappedByNow()
    {
        var o = new Scenario().State(SessionState.Idle, 0, 300).Pin(Acme, 0).Run(0, 300, now: 50);

        Assert.Equal(At(50), Assert.Single(o.Slices).EndUtc);
    }

    [Fact]
    public void OpenPin_WithPinMaxMinutesZero_RunsUntilNow()
    {
        var o = new Scenario()
            .With(s => s with { PinMaxMinutes = 0 })
            .State(SessionState.Idle, 0, 300).Pin(Acme, 0)
            .Run(0, 300, now: 280);

        Assert.Equal(At(280), Assert.Single(o.Slices).EndUtc);
    }

    [Fact]
    public void ClosedPin_UsesItsEnd()
    {
        var o = new Scenario().State(SessionState.Idle, 0, 300).Pin(Acme, 0, 200).Run(0, 300);

        Assert.Equal(At(200), Assert.Single(o.Slices).EndUtc);
    }
}

public sealed class ManualEntryTests
{
    private const int P = 9;

    [Fact]
    public void ManualEntry_InLockedTime_Accrues()
    {
        var o = new Scenario().State(SessionState.Locked, 0, 60).Manual(1, Acme, 10, 40).Run(0, 60);

        var slice = Assert.Single(o.Slices);
        Assert.Equal((At(10), At(40)), (slice.StartUtc, slice.EndUtc));
        Assert.True(slice.IsManual);
        Assert.True(slice.IsForeground);
        Assert.Equal(
            [new GapSlice(At(0), At(10), GapReason.Locked), new GapSlice(At(40), At(60), GapReason.Locked)],
            o.Result.Gaps);
    }

    [Fact]
    public void ManualEntry_OutsideAnySessionStateRow_Accrues()
    {
        var o = new Scenario().Active(0, 10).Manual(1, Acme, 5, 45).Run(0, 60);

        Assert.Equal(40, o.Minutes(Acme), P);
        Assert.Equal(40, o.Minutes(Acme, AllocationMode.ForegroundOnly), P);
    }

    [Fact]
    public void ManualEntry_OverADifferentComputerTopic_TurnsItIntoBackground_AndWarns()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Globex)
            .Active(0, 60).Focus(1, 0, 60)
            .Manual(7, Acme, 10, 40)
            .Run(0, 60);

        Assert.True(o.SliceAt(5, Globex)!.IsForeground);
        Assert.False(o.SliceAt(20, Globex)!.IsForeground);
        Assert.Equal(0.3, o.SliceAt(20, Globex)!.WeightedShare, P);
        Assert.Equal(21, o.Minutes(Acme), P);
        Assert.Equal(30 + 9, o.Minutes(Globex), P);
        Assert.Equal([new OverlapWarning(7, At(10), At(40))], o.Result.Overlaps);
    }

    [Fact]
    public void ManualEntry_OnTheComputerForegroundTopic_CountsOnce_AndDoesNotWarn()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Active(0, 60).Focus(1, 0, 60)
            .Manual(7, Acme, 10, 40)
            .Run(0, 60);

        Assert.Equal(60, o.Minutes(Acme), P);
        Assert.True(o.SliceAt(20, Acme)!.IsManual);
        Assert.False(o.SliceAt(5, Acme)!.IsManual);
        Assert.Equal(3, o.Slices.Count);
        Assert.Empty(o.Result.Overlaps);
    }

    [Fact]
    public void TwoOverlappingManualEntries_ShareTheForeground()
    {
        var o = new Scenario().Manual(1, Acme, 0, 30).Manual(2, Globex, 20, 50).Run(0, 60);

        Assert.Equal(0.5, o.SliceAt(25, Acme)!.WeightedShare, P);
        Assert.Equal(0.5, o.SliceAt(25, Globex)!.ForegroundOnlyShare, P);
        Assert.Equal(25, o.Minutes(Acme), P);
        Assert.Equal(25, o.Minutes(Globex), P);
        Assert.Equal(30, o.Minutes(Acme, AllocationMode.Full), P);
    }

    [Fact]
    public void TwoOverlappingManualEntries_OfTheSameTopic_CountOnce()
    {
        var o = new Scenario().Manual(1, Acme, 0, 30).Manual(2, Acme, 20, 50).Run(0, 60);

        var slice = Assert.Single(o.Slices);
        Assert.Equal((At(0), At(50)), (slice.StartUtc, slice.EndUtc));
    }

    [Fact]
    public void OpenManualEntry_IsCappedByManualTimerMaxHours()
    {
        var o = new Scenario().Manual(1, Acme, 0).Run(0, 600, now: 600);

        Assert.Equal(At(240), Assert.Single(o.Slices).EndUtc);
    }

    [Fact]
    public void OpenManualEntry_IsCappedByNow()
    {
        var o = new Scenario().Manual(1, Acme, 0).Run(0, 600, now: 90);

        Assert.Equal(At(90), Assert.Single(o.Slices).EndUtc);
    }

    [Fact]
    public void BreakEntry_AccruesNothing_AndDismissesTheGap()
    {
        var o = new Scenario().State(SessionState.Locked, 0, 60).Manual(1, null, 0, 60).Run(0, 60);

        Assert.Empty(o.Slices);
        Assert.Empty(o.Result.Gaps);
    }

    [Fact]
    public void BreakEntry_DoesNotTakeTheForegroundFromTheComputer()
    {
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Active(0, 60).Focus(1, 0, 60)
            .Manual(3, null, 10, 20)
            .Run(0, 60);

        var slice = Assert.Single(o.Slices);
        Assert.True(slice.IsForeground);
        Assert.False(slice.IsManual);
        // Working on the computer during a declared break is reported.
        Assert.Equal([new OverlapWarning(3, At(10), At(20))], o.Result.Overlaps);
    }
}

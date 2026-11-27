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
    public void TouchQualificationInstant_IsAChangePoint()
    {
        // The Acme window is focused under a more specific Rdp session (Globex): Acme is touched, and becomes
        // background once the focus has lasted MinTouchSeconds.
        var o = new Scenario()
            .Signal(1).Assign(1, Acme)
            .Signal(2, SignalSource.Rdp).Assign(2, Globex)
            .Active(0, 60)
            .Focus(1, 0, 60)
            .Focus(2, 0, 60)
            .Run(0, 60);

        Assert.Equal(1.0, o.SliceAt(Sec(1), Globex)!.WeightedShare);
        Assert.Null(o.SliceAt(Sec(1), Acme));
        var background = Assert.Single(o.Slices, s => s.TopicId == Acme);
        Assert.Equal(At(Sec(3)), background.StartUtc);
        Assert.Equal(At(60), background.EndUtc);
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

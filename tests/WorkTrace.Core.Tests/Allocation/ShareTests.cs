using WorkTrace.Core.Model;
using static WorkTrace.Core.Tests.Allocation.Scenario;

namespace WorkTrace.Core.Tests.Allocation;

/// <summary>The shares table of design section 4, every mode, plus the private-foreground rule.</summary>
public sealed class ShareTests
{
    private const int P = 9;

    /// <summary>f = 1 (computer foreground Acme), b = 2 (pins Globex and Initech).</summary>
    private static Outcome OneForegroundTwoBackgroundScenario(Func<TrackerSettings, TrackerSettings>? settings = null) =>
        new Scenario()
            .With(settings ?? (s => s))
            .Signal(1).Assign(1, Acme)
            .Active(0, 60).Focus(1, 0, 60)
            .Pin(Globex, 0, 60).Pin(Initech, 0, 60)
            .Run(0, 60);

    [Theory]
    [InlineData(AllocationMode.Weighted, 0.7, 0.15)]
    [InlineData(AllocationMode.Equal, 1.0 / 3, 1.0 / 3)]
    [InlineData(AllocationMode.Full, 1.0, 1.0)]
    [InlineData(AllocationMode.ForegroundOnly, 1.0, 0.0)]
    public void OneForegroundTwoBackground(AllocationMode mode, double foreground, double background)
    {
        var o = OneForegroundTwoBackgroundScenario();

        Assert.Equal(foreground, o.SliceAt(30, Acme)!.ShareFor(mode), P);
        Assert.Equal(background, o.SliceAt(30, Globex)!.ShareFor(mode), P);
        Assert.Equal(background, o.SliceAt(30, Initech)!.ShareFor(mode), P);
        Assert.Equal(60 * foreground, o.Minutes(Acme, mode), P);
    }

    [Fact]
    public void ForegroundWeightComesFromSettings()
    {
        var o = OneForegroundTwoBackgroundScenario(s => s with { ForegroundWeight = 0.5 });

        Assert.Equal(0.5, o.SliceAt(30, Acme)!.WeightedShare, P);
        Assert.Equal(0.25, o.SliceAt(30, Globex)!.WeightedShare, P);
    }

    [Theory]
    [InlineData(AllocationMode.Weighted, 0.5)]
    [InlineData(AllocationMode.Equal, 0.5)]
    [InlineData(AllocationMode.Full, 1.0)]
    [InlineData(AllocationMode.ForegroundOnly, 0.5)]
    public void TwoForegroundNoBackground(AllocationMode mode, double share)
    {
        var o = new Scenario().Manual(1, Acme, 0, 60).Manual(2, Globex, 0, 60).Run(0, 60);

        Assert.Equal(share, o.SliceAt(30, Acme)!.ShareFor(mode), P);
        Assert.Equal(share, o.SliceAt(30, Globex)!.ShareFor(mode), P);
    }

    [Theory]
    [InlineData(AllocationMode.Weighted, 0.35, 0.3)]
    [InlineData(AllocationMode.Equal, 1.0 / 3, 1.0 / 3)]
    [InlineData(AllocationMode.Full, 1.0, 1.0)]
    [InlineData(AllocationMode.ForegroundOnly, 0.5, 0.0)]
    public void TwoForegroundOneBackground(AllocationMode mode, double foreground, double background)
    {
        var o = new Scenario()
            .State(SessionState.Idle, 0, 60)
            .Manual(1, Acme, 0, 60).Manual(2, Globex, 0, 60)
            .Pin(Initech, 0, 60)
            .Run(0, 60);

        Assert.Equal(foreground, o.SliceAt(30, Acme)!.ShareFor(mode), P);
        Assert.Equal(foreground, o.SliceAt(30, Globex)!.ShareFor(mode), P);
        Assert.Equal(background, o.SliceAt(30, Initech)!.ShareFor(mode), P);
    }

    [Theory]
    [InlineData(AllocationMode.Weighted, 0.5)]
    [InlineData(AllocationMode.Equal, 0.5)]
    [InlineData(AllocationMode.Full, 1.0)]
    [InlineData(AllocationMode.ForegroundOnly, 0.0)]
    public void NoForegroundTwoBackground(AllocationMode mode, double share)
    {
        var o = new Scenario().State(SessionState.Idle, 0, 60).Pin(Acme, 0, 60).Pin(Globex, 0, 60).Run(0, 60);

        Assert.Equal(share, o.SliceAt(30, Acme)!.ShareFor(mode), P);
        Assert.Equal(share, o.SliceAt(30, Globex)!.ShareFor(mode), P);
    }

    // ---- Private / Ignored / Unassigned foreground ----

    private static Outcome ForegroundWithPin(Action<Scenario> classify, bool release) =>
        new Scenario()
            .With(s => s with { PrivateForegroundReleasesShare = release })
            .Signal(1).Apply(classify)
            .Active(0, 60).Focus(1, 0, 60)
            .Pin(Acme, 0, 60)
            .Run(0, 60);

    public static TheoryData<string> Dispositions => ["private", "ignored"];

    private static (AllocationBucket, long?) Classify(Scenario s, string disposition)
    {
        if (disposition == "private")
        {
            s.AssignPrivate(1);
            return Outcome.Private;
        }

        s.AssignIgnored(1);
        return Outcome.Ignored;
    }

    [Theory]
    [MemberData(nameof(Dispositions))]
    public void PrivateOrIgnoredForeground_ByDefaultKeepsItsWeightedShare(string disposition)
    {
        (AllocationBucket, long?) bucket = default;
        var o = ForegroundWithPin(s => bucket = Classify(s, disposition), release: false);

        var fg = o.SliceAt(30, bucket)!;
        Assert.True(fg.IsForeground);
        Assert.Equal(0.7, fg.WeightedShare, P);
        Assert.Equal(0.5, fg.EqualShare, P);
        Assert.Equal(0.3, o.SliceAt(30, Acme)!.WeightedShare, P);
    }

    [Theory]
    [MemberData(nameof(Dispositions))]
    public void PrivateOrIgnoredForeground_WithRelease_BackgroundTakesTheWholeTime(string disposition)
    {
        (AllocationBucket, long?) bucket = default;
        var o = ForegroundWithPin(s => bucket = Classify(s, disposition), release: true);

        var fg = o.SliceAt(30, bucket)!;
        Assert.True(fg.IsForeground);
        Assert.Equal(0.0, fg.WeightedShare);
        Assert.Equal(0.0, fg.EqualShare);
        Assert.Equal(1.0, fg.FullShare);
        Assert.Equal(1.0, fg.ForegroundOnlyShare);

        var bg = o.SliceAt(30, Acme)!;
        Assert.Equal(1.0, bg.WeightedShare, P);
        Assert.Equal(1.0, bg.EqualShare, P);
        Assert.Equal(1.0, bg.FullShare);
        Assert.Equal(0.0, bg.ForegroundOnlyShare);
        Assert.Equal(60, o.Minutes(Acme), P);
    }

    [Fact]
    public void PrivateForeground_WithRelease_ButNoBackground_KeepsTheWholeTime()
    {
        var o = new Scenario()
            .With(s => s with { PrivateForegroundReleasesShare = true })
            .Signal(1).AssignPrivate(1)
            .Active(0, 60).Focus(1, 0, 60)
            .Run(0, 60);

        Assert.Equal(1.0, Assert.Single(o.Slices).WeightedShare);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnassignedForeground_AlwaysKeepsItsShare(bool release)
    {
        var o = ForegroundWithPin(_ => { }, release);

        var fg = o.SliceAt(30, Outcome.Unassigned)!;
        Assert.True(fg.IsForeground);
        Assert.Equal(0.7, fg.WeightedShare, P);
        Assert.Equal(0.3, o.SliceAt(30, Acme)!.WeightedShare, P);
    }

    [Fact]
    public void PrivateComputerForeground_UnderManualEntry_IsBackgroundAndReleaseDoesNotApply()
    {
        var o = new Scenario()
            .With(s => s with { PrivateForegroundReleasesShare = true })
            .Signal(1).AssignPrivate(1)
            .Active(0, 60).Focus(1, 0, 60)
            .Manual(1, Acme, 0, 60)
            .Run(0, 60);

        Assert.Equal(0.7, o.SliceAt(30, Acme)!.WeightedShare, P);
        var priv = o.SliceAt(30, Outcome.Private)!;
        Assert.False(priv.IsForeground);
        Assert.Equal(0.3, priv.WeightedShare, P);
    }
}

internal static class ScenarioExtensions
{
    public static Scenario Apply(this Scenario scenario, Action<Scenario> action)
    {
        action(scenario);
        return scenario;
    }
}

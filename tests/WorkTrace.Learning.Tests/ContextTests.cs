using WorkTrace.Core.Model;

namespace WorkTrace.Learning.Tests;

public sealed class ContextFeatureBuilderTests
{
    private readonly ContextFeatureBuilder _builder = new();
    private long _spanId;

    private Span Present(long signal, double from, double to) => new(++_spanId, signal, SpanKind.Present, Synth.At(from), Synth.At(to));
    private Span Focused(long signal, double from, double to) => new(++_spanId, signal, SpanKind.Focused, Synth.At(from), Synth.At(to));

    private static readonly Signal Vpn = Synth.Signal(100, SignalSource.Vpn, "Acme-VPN", attributes: Synth.Attrs((AttrKeys.Adapter, "Acme-VPN")));
    private static readonly Signal Share = Synth.Signal(101, SignalSource.SmbShare, @"\\FS-ACME\Projekty", attributes: Synth.Attrs((AttrKeys.Share, @"\\FS-ACME\Projekty")));
    private static readonly Signal Rdp = Synth.Signal(1, SignalSource.Rdp, "srv-acme-db01", process: "mstsc");
    private static readonly Signal Doc = Synth.Signal(2, SignalSource.OfficeDoc, @"C:\x.xlsx", process: "excel");

    [Fact]
    public void ContextPresentDuringMostOfTheFocusedTime_BecomesALowerCaseToken()
    {
        var spans = new[]
        {
            Focused(1, 0, 60), Present(1, 0, 120),
            Present(100, 0, 45),          // VPN covers 45 of 60 focused minutes
            Present(101, 50, 200),        // share covers only 10 of them
        };

        var result = _builder.Build([Rdp, Vpn, Share], spans);

        Assert.Equal(["vpn:acme-vpn"], result[1]);
        Assert.False(result.ContainsKey(100));
        Assert.False(result.ContainsKey(101));
    }

    [Fact]
    public void FocusedTimeAcrossSeveralSpans_IsAddedUp()
    {
        var spans = new[]
        {
            Focused(2, 0, 10), Focused(2, 100, 110), Focused(2, 200, 210),
            Present(100, 95, 215),        // 20 of 30 focused minutes
            Present(101, 0, 12), Present(101, 0, 12), // duplicate rows do not double count: 10 of 30
        };

        var result = _builder.Build([Doc, Vpn, Share], spans);

        Assert.Equal(["vpn:acme-vpn"], result[2]);
    }

    [Fact]
    public void BothContexts_AreReported_Sorted()
    {
        var spans = new[] { Focused(1, 0, 10), Present(100, 0, 10), Present(101, 0, 10) };

        var result = _builder.Build([Rdp, Vpn, Share], spans);

        Assert.Equal([@"share:\\fs-acme\projekty", "vpn:acme-vpn"], result[1]);
    }

    [Fact]
    public void SignalWithoutFocus_UsesItsPresentTime_WithoutAnyTime_IsLeftOut()
    {
        var ssh = Synth.Signal(3, SignalSource.Ssh, "admin@acme-db", process: "ssh");
        var spans = new[] { Present(3, 0, 30), Present(100, 0, 30) };

        var result = _builder.Build([ssh, Doc, Vpn], spans);

        Assert.Equal(["vpn:acme-vpn"], result[3]);
        Assert.False(result.ContainsKey(2));
    }
}

public sealed class ContextPropagatorTests
{
    private const long TopicA = 10;
    private const long TopicB = 20;

    private readonly ContextPropagator _propagator = new();
    private readonly List<Span> _spans = [];
    private long _spanId;

    private static readonly Signal LabelledA = Synth.Signal(1, SignalSource.Rdp, "srv-acme-db01", process: "mstsc");
    private static readonly Signal LabelledB = Synth.Signal(2, SignalSource.Rdp, "srv-globex-db01", process: "mstsc");
    private static readonly Signal Candidate = Synth.Signal(3, SignalSource.TerminalTab, "deploy.ps1", process: "windowsterminal");

    private static readonly Assignment AssignedA = new() { SignalId = 1, Disposition = Disposition.Topic, TopicId = TopicA, Method = AssignmentMethod.Label };
    private static readonly Assignment AssignedB = new() { SignalId = 2, Disposition = Disposition.Topic, TopicId = TopicB, Method = AssignmentMethod.Rule };
    private static readonly Assignment Unassigned = new() { SignalId = 3, Disposition = Disposition.Unassigned };

    private void Focus(long signal, double from, double to) =>
        _spans.Add(new Span(++_spanId, signal, SpanKind.Focused, Synth.At(from), Synth.At(to)));

    /// <summary>The candidate is focused for 5 minutes, then the given signal for 10, once per day.</summary>
    private void Occasions(params long[] neighbourPerOccasion)
    {
        for (var day = 0; day < neighbourPerOccasion.Length; day++)
        {
            var start = day * 24 * 60.0;
            Focus(3, start, start + 5);
            Focus(neighbourPerOccasion[day], start + 5, start + 15);
        }
    }

    private IReadOnlyList<Suggestion> Propose(Signal? candidate = null, params Assignment[] extra) => _propagator.Propose(new PropagationInput
    {
        Signals = [LabelledA, LabelledB, candidate ?? Candidate],
        Assignments = [AssignedA, AssignedB, .. extra.Length > 0 ? extra : [Unassigned]],
        Spans = _spans,
        Settings = new TrackerSettings(),
    });

    [Fact]
    public void DominantTopic_OnSeveralOccasions_IsProposed()
    {
        Occasions(1, 1, 1, 1);

        var s = Assert.Single(Propose());

        Assert.Equal(SuggestionKind.AssignSignal, s.Kind);
        Assert.Equal(3, s.SignalId);
        Assert.Equal(TopicA, s.TopicId);
        Assert.Equal(1.0, s.Confidence, 6);
        Assert.Equal("assign:3:10", s.DedupKey);
        Assert.Contains("4 z 4", s.Evidence);
    }

    [Fact]
    public void MostlyOneTopic_IsProposed_WithItsShareAsConfidence()
    {
        Occasions(1, 1, 1, 1, 1, 1, 1, 2);

        var s = Assert.Single(Propose());

        Assert.Equal(TopicA, s.TopicId);
        Assert.Equal(7.0 / 8, s.Confidence, 6);
    }

    [Fact]
    public void AmbiguousNeighbourhood_YieldsNothing()
    {
        Occasions(1, 2, 1, 2, 1, 2);

        Assert.Empty(Propose());
    }

    [Fact]
    public void MixedWithinEachOccasion_YieldsNothing()
    {
        for (var day = 0; day < 4; day++)
        {
            var start = day * 24 * 60.0;
            Focus(3, start, start + 5);
            Focus(1, start + 5, start + 10);
            Focus(2, start + 10, start + 15);
        }

        Assert.Empty(Propose());
    }

    [Fact]
    public void OneOccasion_IsNotEnough_EvenWhenLong()
    {
        Focus(3, 0, 5);
        Focus(1, 5, 15);
        Focus(3, 15, 20);
        Focus(1, 20, 300);

        Assert.Empty(Propose());
    }

    [Fact]
    public void UnknownOrPrivateSignals_AreNeverProposed()
    {
        Occasions(1, 1, 1, 1);

        Assert.Empty(Propose(Candidate with { Privacy = PrivacyClass.Unknown }));
        Assert.Empty(Propose(Candidate with { Privacy = PrivacyClass.Private }));
        Assert.Empty(Propose(Candidate with { Privacy = PrivacyClass.Ignored }));
    }

    [Fact]
    public void AlreadyAssignedSignals_AreNotProposed()
    {
        Occasions(1, 1, 1, 1);

        Assert.Empty(Propose(null, Unassigned with { Disposition = Disposition.Topic, TopicId = TopicB, Method = AssignmentMethod.Label }));
        Assert.Empty(Propose(null, Unassigned with { Disposition = Disposition.Ignored }));
    }

    [Fact]
    public void SignalWithoutAssignmentRow_CountsAsUnassigned()
    {
        Occasions(1, 1, 1);

        var s = Assert.Single(_propagator.Propose(new PropagationInput
        {
            Signals = [LabelledA, Candidate],
            Assignments = [AssignedA],
            Spans = _spans,
            Settings = new TrackerSettings(),
        }));
        Assert.Equal(TopicA, s.TopicId);
    }

    [Fact]
    public void PropagatedAssignments_AreNotEvidence()
    {
        Occasions(1, 1, 1, 1);

        var result = _propagator.Propose(new PropagationInput
        {
            Signals = [LabelledA, Candidate],
            Assignments = [AssignedA with { Method = AssignmentMethod.Propagation }, Unassigned],
            Spans = _spans,
            Settings = new TrackerSettings(),
        });

        Assert.Empty(result);
    }

    [Fact]
    public void NeighboursOutsideTheWindow_DoNotCount()
    {
        for (var day = 0; day < 4; day++)
        {
            var start = day * 24 * 60.0;
            Focus(3, start, start + 5);
            Focus(1, start + 30, start + 40); // 25 minutes later: outside the 10-minute window
        }

        Assert.Empty(Propose());
    }
}

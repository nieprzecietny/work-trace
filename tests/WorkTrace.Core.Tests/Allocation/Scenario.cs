using WorkTrace.Core.Allocation;
using WorkTrace.Core.Model;

namespace WorkTrace.Core.Tests.Allocation;

/// <summary>
/// Fluent builder for allocation timelines. Times are minutes after <see cref="T0"/> (fractions allowed).
/// All data is synthetic (topics are invented clients such as "acme" and "globex").
/// </summary>
internal sealed class Scenario
{
    public static readonly DateTimeOffset T0 = new(2026, 3, 2, 8, 0, 0, TimeSpan.Zero);

    public const long Acme = 1;
    public const long Globex = 2;
    public const long Initech = 3;
    public const long Umbrella = 4;

    private readonly List<Span> _spans = [];
    private readonly List<SessionStateSpan> _states = [];
    private readonly Dictionary<long, SignalSource> _sources = [];
    private readonly List<Assignment> _assignments = [];
    private readonly List<Topic> _topics = [];
    private readonly List<Pin> _pins = [];
    private readonly List<ManualEntry> _manual = [];
    private long _nextId = 1;

    public TrackerSettings Settings { get; set; } = new();

    public static DateTimeOffset At(double minutes) => T0 + TimeSpan.FromTicks((long)Math.Round(minutes * TimeSpan.TicksPerMinute));

    public static double Sec(double seconds) => seconds / 60.0;

    public Scenario With(Func<TrackerSettings, TrackerSettings> change)
    {
        Settings = change(Settings);
        return this;
    }

    /// <summary>Declares a signal and its source (default: a Window).</summary>
    public Scenario Signal(long id, SignalSource source = SignalSource.Window)
    {
        _sources[id] = source;
        return this;
    }

    public Scenario Assign(long signalId, long topicId, double? from = null, double? to = null) =>
        AddAssignment(signalId, Disposition.Topic, topicId, from, to);

    public Scenario AssignPrivate(long signalId, double? from = null, double? to = null) =>
        AddAssignment(signalId, Disposition.Private, null, from, to);

    public Scenario AssignIgnored(long signalId, double? from = null, double? to = null) =>
        AddAssignment(signalId, Disposition.Ignored, null, from, to);

    private Scenario AddAssignment(long signalId, Disposition disposition, long? topicId, double? from, double? to)
    {
        _assignments.Add(new Assignment
        {
            SignalId = signalId,
            Disposition = disposition,
            TopicId = topicId,
            Method = AssignmentMethod.Label,
            FromUtc = from is { } f ? At(f) : null,
            ToUtc = to is { } t ? At(t) : null,
        });
        return this;
    }

    public Scenario Topic(long id, int? decayMinutes = null)
    {
        _topics.Add(new Topic { Id = id, Name = $"client-{id}", DecayMinutes = decayMinutes });
        return this;
    }

    public Scenario State(SessionState state, double from, double to)
    {
        _states.Add(new SessionStateSpan(_nextId++, state, At(from), At(to)));
        return this;
    }

    public Scenario Active(double from, double to) => State(SessionState.Active, from, to);

    public Scenario Present(long signalId, double from, double to)
    {
        _spans.Add(new Span(_nextId++, signalId, SpanKind.Present, At(from), At(to)));
        return this;
    }

    /// <summary>A Focused span only (no Present span).</summary>
    public Scenario FocusOnly(long signalId, double from, double to)
    {
        _spans.Add(new Span(_nextId++, signalId, SpanKind.Focused, At(from), At(to)));
        return this;
    }

    /// <summary>A Focused span plus a Present span over the same period.</summary>
    public Scenario Focus(long signalId, double from, double to) => Present(signalId, from, to).FocusOnly(signalId, from, to);

    public Scenario Pin(long topicId, double from, double? to = null)
    {
        _pins.Add(new Pin { Id = _nextId++, TopicId = topicId, StartUtc = At(from), EndUtc = to is { } t ? At(t) : null });
        return this;
    }

    public Scenario Manual(long entryId, long? topicId, double from, double? to = null)
    {
        _manual.Add(new ManualEntry
        {
            Id = entryId,
            TopicId = topicId,
            StartUtc = At(from),
            EndUtc = to is { } t ? At(t) : null,
        });
        return this;
    }

    public AllocationInput Input(double from, double to, double? now = null) => new()
    {
        FromUtc = At(from),
        ToUtc = At(to),
        NowUtc = At(now ?? to),
        Settings = Settings,
        Spans = _spans.ToList(),
        SessionStates = _states.ToList(),
        SignalSources = new Dictionary<long, SignalSource>(_sources),
        Assignments = _assignments.ToList(),
        Topics = _topics.ToList(),
        Pins = _pins.ToList(),
        ManualEntries = _manual.ToList(),
    };

    public Outcome Run(double from, double to, double? now = null)
    {
        var input = Input(from, to, now);
        var result = new AllocationEngine().Allocate(input);
        Invariants.AssertHold(input, result);
        return new Outcome(result);
    }
}

/// <summary>Read helpers over an allocation result.</summary>
internal sealed record Outcome(AllocationResult Result)
{
    public IReadOnlyList<AllocationSlice> Slices => Result.Slices;

    public static (AllocationBucket, long?) TopicKey(long id) => (AllocationBucket.Topic, id);

    public static readonly (AllocationBucket, long?) Unassigned = (AllocationBucket.Unassigned, null);
    public static readonly (AllocationBucket, long?) Private = (AllocationBucket.Private, null);
    public static readonly (AllocationBucket, long?) Ignored = (AllocationBucket.Ignored, null);

    /// <summary>Total allocated minutes of a topic in a mode.</summary>
    public double Minutes(long topicId, AllocationMode mode = AllocationMode.Weighted) =>
        Minutes((AllocationBucket.Topic, topicId), mode);

    public double Minutes((AllocationBucket Bucket, long? TopicId) thread, AllocationMode mode = AllocationMode.Weighted) =>
        Slices.Where(s => s.Bucket == thread.Bucket && s.TopicId == thread.TopicId)
            .Sum(s => s.Length.TotalMinutes * s.ShareFor(mode));

    /// <summary>The slices covering the instant (minutes after T0).</summary>
    public IReadOnlyList<AllocationSlice> At(double minute)
    {
        var t = Scenario.At(minute);
        return Slices.Where(s => s.StartUtc <= t && t < s.EndUtc).ToList();
    }

    public AllocationSlice? SliceAt(double minute, long topicId) => SliceAt(minute, (AllocationBucket.Topic, topicId));

    public AllocationSlice? SliceAt(double minute, (AllocationBucket Bucket, long? TopicId) thread) =>
        At(minute).SingleOrDefault(s => s.Bucket == thread.Bucket && s.TopicId == thread.TopicId);

    public AllocationSlice Fg(double minute) => At(minute).Single(s => s.IsForeground);
}

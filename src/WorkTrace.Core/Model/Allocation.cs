using System.Collections.Frozen;

namespace WorkTrace.Core.Model;

/// <summary>
/// Everything the allocation engine needs. The engine is a pure function of this input.
/// The caller must load spans, pins and manual entries starting at <c>FromUtc - Lookback</c> so that the
/// "last touch within N minutes" rule can be evaluated at the start of the range; output is clipped to
/// [FromUtc, ToUtc).
/// </summary>
public sealed record AllocationInput
{
    public required DateTimeOffset FromUtc { get; init; }
    public required DateTimeOffset ToUtc { get; init; }

    /// <summary>Open manual entries and pins are treated as ending here.</summary>
    public required DateTimeOffset NowUtc { get; init; }

    public required TrackerSettings Settings { get; init; }

    public IReadOnlyList<Span> Spans { get; init; } = [];
    public IReadOnlyList<SessionStateSpan> SessionStates { get; init; } = [];

    /// <summary>Source of every signal referenced by <see cref="Spans"/> (needed for specificity).</summary>
    public IReadOnlyDictionary<long, SignalSource> SignalSources { get; init; } = FrozenDictionary<long, SignalSource>.Empty;

    /// <summary>Unscoped and time-scoped assignments. A signal without any assignment is Unassigned.</summary>
    public IReadOnlyList<Assignment> Assignments { get; init; } = [];

    /// <summary>Topics, for decay overrides. Unknown topic ids use the global decay.</summary>
    public IReadOnlyList<Topic> Topics { get; init; } = [];

    public IReadOnlyList<Pin> Pins { get; init; } = [];
    public IReadOnlyList<ManualEntry> ManualEntries { get; init; } = [];

    /// <summary>How far before FromUtc the caller has to load data.</summary>
    public static TimeSpan Lookback(TrackerSettings settings, IEnumerable<Topic> topics)
    {
        var minutes = settings.DecayMinutes;
        foreach (var topic in topics)
        {
            if (topic.DecayMinutes is { } own && own > minutes)
            {
                minutes = own;
            }
        }

        return TimeSpan.FromMinutes(minutes);
    }
}

/// <summary>
/// One bucket's part of one elementary interval. Shares are fractions (0..1) of the interval's duration.
/// Weighted, Equal and ForegroundOnly shares of all slices of one interval sum to 1; Full shares may sum to more.
/// </summary>
public sealed record AllocationSlice
{
    public required DateTimeOffset StartUtc { get; init; }
    public required DateTimeOffset EndUtc { get; init; }
    public required AllocationBucket Bucket { get; init; }
    /// <summary>Set when Bucket is Topic.</summary>
    public long? TopicId { get; init; }
    /// <summary>The bucket was the foreground thread in this interval.</summary>
    public bool IsForeground { get; init; }
    /// <summary>The bucket was active because of a manual entry.</summary>
    public bool IsManual { get; init; }
    public double WeightedShare { get; init; }
    public double EqualShare { get; init; }
    public double FullShare { get; init; }
    public double ForegroundOnlyShare { get; init; }

    public TimeSpan Length => EndUtc - StartUtc;

    public double ShareFor(AllocationMode mode) => mode switch
    {
        AllocationMode.Weighted => WeightedShare,
        AllocationMode.Equal => EqualShare,
        AllocationMode.Full => FullShare,
        AllocationMode.ForegroundOnly => ForegroundOnlyShare,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    public TimeSpan DurationFor(AllocationMode mode) => Length * ShareFor(mode);
}

/// <summary>An idle/locked/suspended period not covered by a manual entry or a pin; offered for one-click assignment.</summary>
public sealed record GapSlice(DateTimeOffset StartUtc, DateTimeOffset EndUtc, GapReason Reason);

/// <summary>A manual entry overlapped tracked computer activity on another thread.</summary>
public sealed record OverlapWarning(long ManualEntryId, DateTimeOffset StartUtc, DateTimeOffset EndUtc);

public sealed record AllocationResult(
    IReadOnlyList<AllocationSlice> Slices,
    IReadOnlyList<GapSlice> Gaps,
    IReadOnlyList<OverlapWarning> Overlaps);

/// <param name="Minutes">Rounding step in minutes; 0 disables rounding.</param>
/// <param name="RoundUp">True rounds up to the step, false rounds to the nearest step.</param>
public sealed record RoundingRule(int Minutes, bool RoundUp = false)
{
    public static RoundingRule None { get; } = new(0);
}

/// <summary>Time of one bucket on one local day, in one allocation mode.</summary>
/// <param name="Duration">Allocated time in the requested mode, after rounding.</param>
/// <param name="ForegroundDuration">Wall-clock time the bucket was the foreground thread.</param>
/// <param name="ManualDuration">Part of Duration that came from manual entries.</param>
public sealed record TopicTotal(
    AllocationBucket Bucket,
    long? TopicId,
    DateOnly Day,
    TimeSpan Duration,
    TimeSpan ForegroundDuration,
    TimeSpan ManualDuration);

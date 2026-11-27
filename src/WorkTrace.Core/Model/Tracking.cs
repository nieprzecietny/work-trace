namespace WorkTrace.Core.Model;

/// <summary>A persisted interval during which a signal was present or focused. Half-open: [StartUtc, EndUtc).</summary>
public sealed record Span(long Id, long SignalId, SpanKind Kind, DateTimeOffset StartUtc, DateTimeOffset EndUtc)
{
    public TimeSpan Duration => EndUtc - StartUtc;
}

/// <summary>
/// A persisted interval of one session state. Time not covered by any row means the tracker was not running
/// and accrues nothing.
/// </summary>
public sealed record SessionStateSpan(long Id, SessionState State, DateTimeOffset StartUtc, DateTimeOffset EndUtc);

/// <summary>Everything the capture loop knows at one tick, after normalization and the privacy gate.</summary>
/// <param name="ForegroundWindow">Handle of the foreground top-level window; 0 when none.</param>
/// <param name="Signals">
/// All currently known signals. A signal is focused when <c>WindowHandle != 0</c>,
/// <c>WindowHandle == ForegroundWindow</c> and <c>IsActiveInWindow</c>.
/// </param>
public sealed record Snapshot(
    DateTimeOffset AtUtc,
    nint ForegroundWindow,
    SessionState State,
    IReadOnlyList<NormalizedSignal> Signals);

public sealed record SpanStart(NormalizedSignal Signal, SpanKind Kind, DateTimeOffset StartUtc);

public sealed record SpanStop(SignalKey Identity, SpanKind Kind, DateTimeOffset EndUtc);

/// <summary>
/// The persistence operations produced by one tracker step. Applied atomically by <c>ITrackingStore.ApplyAsync</c>:
/// 1. every span in <see cref="Stopped"/> is closed at its EndUtc;
/// 2. every span in <see cref="Started"/> is opened (its signal upserted first);
/// 3. every span still open is extended to <see cref="AtUtc"/> (heartbeat, bounds data loss on a crash);
/// 4. the session state row is extended, or closed and a new one opened when the state changed.
/// At most one open span exists per (signal, kind).
/// </summary>
public sealed record SpanDelta
{
    public required DateTimeOffset AtUtc { get; init; }

    public required SessionState State { get; init; }

    /// <summary>
    /// True when the tracker detected a time jump (sleep, hang) since the previous snapshot.
    /// The tracker has already stopped all spans at the last known time; the store must also end the current
    /// session-state row at its existing end instead of extending it across the jump.
    /// </summary>
    public bool Discontinuity { get; init; }

    public IReadOnlyList<SpanStart> Started { get; init; } = [];

    public IReadOnlyList<SpanStop> Stopped { get; init; } = [];

    /// <summary>Already-tracked signals whose attributes or display name changed; the store merges them.</summary>
    public IReadOnlyList<NormalizedSignal> AttributeUpdates { get; init; } = [];

    public bool IsEmpty => Started.Count == 0 && Stopped.Count == 0 && AttributeUpdates.Count == 0;
}

/// <summary>Aggregated usage of one signal over a period; drives triage ordering and mining.</summary>
public sealed record SignalUsage(
    long SignalId,
    TimeSpan Focused,
    TimeSpan Present,
    DateTimeOffset LastSeenUtc,
    int ActiveDays);

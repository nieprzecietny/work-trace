using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Core.Tracking;

/// <summary>
/// Turns a stream of snapshots into span operations (design section 3). Stateful; not thread-safe.
/// </summary>
/// <remarks>
/// Present spans exist for every signal in the snapshot (context-only sources included: they are evidence for
/// classification and the engine ignores them). Focused spans exist only in Active and Idle. Paused stops
/// everything and starts nothing. Spans start and stop at snapshot times, so consecutive spans tile.
/// </remarks>
public sealed class SpanTracker : ISpanTracker
{
    private readonly TimeSpan _maxGap;
    private readonly HashSet<(SignalKey Identity, SpanKind Kind)> _open = [];
    private readonly Dictionary<SignalKey, NormalizedSignal> _known = [];
    private DateTimeOffset? _last;
    private SessionState? _lastState;

    /// <param name="maxSnapshotGap">A longer gap between snapshots is a discontinuity (sleep, hang).</param>
    public SpanTracker(TimeSpan maxSnapshotGap)
    {
        if (maxSnapshotGap < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(maxSnapshotGap));
        }

        _maxGap = maxSnapshotGap;
    }

    public SpanDelta Apply(Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var at = snapshot.AtUtc;
        var stopped = new List<SpanStop>();
        var discontinuity = false;

        if (_last is { } last && (at < last || at - last > _maxGap))
        {
            discontinuity = true;
            StopAll(last, stopped);
        }

        // Merge duplicate identities: one span per kind, focused if any duplicate is.
        var merged = new Dictionary<SignalKey, (NormalizedSignal Signal, bool Focused)>();
        var order = new List<SignalKey>();
        foreach (var signal in snapshot.Signals)
        {
            var focused = signal.WindowHandle != 0
                && signal.WindowHandle == snapshot.ForegroundWindow
                && signal.IsActiveInWindow;
            if (merged.TryGetValue(signal.Identity, out var existing))
            {
                if (focused && !existing.Focused)
                {
                    merged[signal.Identity] = (signal, true);
                }

                continue;
            }

            merged[signal.Identity] = (signal, focused);
            order.Add(signal.Identity);
        }

        var tracking = snapshot.State != SessionState.Paused;
        var focusAllowed = snapshot.State is SessionState.Active or SessionState.Idle;

        var desired = new HashSet<(SignalKey, SpanKind)>();
        if (tracking)
        {
            foreach (var identity in order)
            {
                desired.Add((identity, SpanKind.Present));
                if (focusAllowed && merged[identity].Focused)
                {
                    desired.Add((identity, SpanKind.Focused));
                }
            }
        }

        // Attribute updates only for signals that were tracked before this snapshot and still are.
        var updates = new List<NormalizedSignal>();
        if (tracking)
        {
            foreach (var identity in order)
            {
                var signal = merged[identity].Signal;
                if (_known.TryGetValue(identity, out var previous) && IsTracked(identity) && HasChanged(previous, signal))
                {
                    updates.Add(signal);
                }
            }
        }

        var toStop = _open.Where(k => !desired.Contains(k)).ToList();
        toStop.Sort(CompareKeys);
        foreach (var key in toStop)
        {
            _open.Remove(key);
            stopped.Add(new SpanStop(key.Identity, key.Kind, at));
        }

        var started = new List<SpanStart>();
        foreach (var identity in order)
        {
            foreach (var kind in (ReadOnlySpan<SpanKind>)[SpanKind.Present, SpanKind.Focused])
            {
                var key = (identity, kind);
                if (desired.Contains(key) && _open.Add(key))
                {
                    started.Add(new SpanStart(merged[identity].Signal, kind, at));
                }
            }
        }

        // Remember the latest version of every signal that still has an open span.
        foreach (var identity in order)
        {
            if (IsTracked(identity))
            {
                _known[identity] = merged[identity].Signal;
            }
        }

        foreach (var identity in _known.Keys.Where(k => !IsTracked(k)).ToList())
        {
            _known.Remove(identity);
        }

        _last = at;
        _lastState = snapshot.State;

        return new SpanDelta
        {
            AtUtc = at,
            State = snapshot.State,
            Discontinuity = discontinuity,
            Started = started,
            Stopped = stopped,
            AttributeUpdates = updates,
        };
    }

    /// <remarks>
    /// Spans stop at <paramref name="atUtc"/>. When that is before the last snapshot, or further after it than the
    /// maximum gap, spans stop at the last snapshot's time instead and <see cref="SpanDelta.Discontinuity"/> is
    /// set. The delta carries the last observed state (Paused when no snapshot was ever applied).
    /// </remarks>
    public SpanDelta Stop(DateTimeOffset atUtc)
    {
        var at = atUtc;
        var discontinuity = false;
        if (_last is { } last && (atUtc < last || atUtc - last > _maxGap))
        {
            at = last;
            discontinuity = true;
        }

        var stopped = new List<SpanStop>();
        StopAll(at, stopped);
        _known.Clear();
        _last = at;

        return new SpanDelta
        {
            AtUtc = at,
            State = _lastState ?? SessionState.Paused,
            Discontinuity = discontinuity,
            Stopped = stopped,
        };
    }

    private bool IsTracked(SignalKey identity) =>
        _open.Contains((identity, SpanKind.Present)) || _open.Contains((identity, SpanKind.Focused));

    private void StopAll(DateTimeOffset at, List<SpanStop> stopped)
    {
        var keys = _open.ToList();
        keys.Sort(CompareKeys);
        foreach (var key in keys)
        {
            stopped.Add(new SpanStop(key.Identity, key.Kind, at));
        }

        _open.Clear();
        _known.Clear();
    }

    private static int CompareKeys((SignalKey Identity, SpanKind Kind) a, (SignalKey Identity, SpanKind Kind) b)
    {
        var c = a.Identity.Source.CompareTo(b.Identity.Source);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(a.Identity.Process, b.Identity.Process);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(a.Identity.Key, b.Identity.Key);
        return c != 0 ? c : a.Kind.CompareTo(b.Kind);
    }

    private static bool HasChanged(NormalizedSignal previous, NormalizedSignal current)
    {
        if (!string.Equals(previous.DisplayName, current.DisplayName, StringComparison.Ordinal)
            || previous.Privacy != current.Privacy
            || previous.Attributes.Count != current.Attributes.Count)
        {
            return true;
        }

        foreach (var (key, value) in previous.Attributes)
        {
            if (!current.Attributes.TryGetValue(key, out var other) || !string.Equals(value, other, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

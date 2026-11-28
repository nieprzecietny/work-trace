using WorkTrace.Core.Model;
using WorkTrace.Core.Abstractions;

namespace WorkTrace.App.Demo;

/// <summary>In-memory <see cref="ITrackingStore"/>. Good enough for demo mode and tests, not tuned for volume.</summary>
public sealed class InMemoryTrackingStore(InMemoryDatabase db) : ITrackingStore
{
    public Task ApplyAsync(SpanDelta delta, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            foreach (var stop in delta.Stopped)
            {
                if (FindSignal(stop.Identity) is { } signal && FindOpen(signal.Id, stop.Kind) is { } index)
                {
                    var span = db.Spans[index];
                    db.Spans[index] = span with { EndUtc = Max(span.StartUtc, stop.EndUtc) };
                    db.OpenSpans.Remove(span.Id);
                }
            }

            foreach (var update in delta.AttributeUpdates)
            {
                Upsert(update, delta.AtUtc);
            }

            foreach (var start in delta.Started)
            {
                var signal = Upsert(start.Signal, delta.AtUtc);
                if (FindOpen(signal.Id, start.Kind) is null)
                {
                    var span = new Span(db.NextId(), signal.Id, start.Kind, start.StartUtc, Max(start.StartUtc, delta.AtUtc));
                    db.Spans.Add(span);
                    db.OpenSpans.Add(span.Id);
                }
            }

            for (var i = 0; i < db.Spans.Count; i++)
            {
                var span = db.Spans[i];
                if (db.OpenSpans.Contains(span.Id) && span.EndUtc < delta.AtUtc)
                {
                    db.Spans[i] = span with { EndUtc = delta.AtUtc };
                    TouchSignal(span.SignalId, delta.AtUtc);
                }
            }

            ApplyState(delta);
            return Task.CompletedTask;
        }
    }

    private void ApplyState(SpanDelta delta)
    {
        var openIndex = db.OpenSessionStateId is { } openId ? db.SessionStates.FindIndex(s => s.Id == openId) : -1;
        if (openIndex >= 0)
        {
            var open = db.SessionStates[openIndex];
            if (!delta.Discontinuity && open.State == delta.State)
            {
                db.SessionStates[openIndex] = open with { EndUtc = Max(open.EndUtc, delta.AtUtc) };
                return;
            }

            if (!delta.Discontinuity)
            {
                db.SessionStates[openIndex] = open with { EndUtc = Max(open.EndUtc, delta.AtUtc) };
            }

            db.OpenSessionStateId = null;
        }

        var row = new SessionStateSpan(db.NextId(), delta.State, delta.AtUtc, delta.AtUtc);
        db.SessionStates.Add(row);
        db.OpenSessionStateId = row.Id;
    }

    public Task<IReadOnlyList<Span>> GetSpansAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult<IReadOnlyList<Span>>(
                [.. db.Spans.Where(s => s.StartUtc < toUtc && s.EndUtc > fromUtc).OrderBy(s => s.StartUtc)]);
        }
    }

    public Task<IReadOnlyList<SessionStateSpan>> GetSessionStatesAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult<IReadOnlyList<SessionStateSpan>>(
                [.. db.SessionStates.Where(s => s.StartUtc < toUtc && s.EndUtc > fromUtc).OrderBy(s => s.StartUtc)]);
        }
    }

    public Task<IReadOnlyList<Signal>> GetAllSignalsAsync(CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult<IReadOnlyList<Signal>>([.. db.Signals]);
        }
    }

    public Task<IReadOnlyList<Signal>> GetSignalsAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
    {
        var set = ids.ToHashSet();
        lock (db.Sync)
        {
            return Task.FromResult<IReadOnlyList<Signal>>([.. db.Signals.Where(s => set.Contains(s.Id))]);
        }
    }

    public Task<Signal?> FindSignalAsync(long id, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            return Task.FromResult(db.Signals.Find(s => s.Id == id));
        }
    }

    public Task<IReadOnlyList<SignalUsage>> GetUsageAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            var result = db.Spans
                .Where(s => s.StartUtc < toUtc && s.EndUtc > fromUtc)
                .GroupBy(s => s.SignalId)
                .Select(g =>
                {
                    TimeSpan Clip(Span s) => Min(s.EndUtc, toUtc) - Max(s.StartUtc, fromUtc);
                    var focused = g.Where(s => s.Kind == SpanKind.Focused).Aggregate(TimeSpan.Zero, (a, s) => a + Clip(s));
                    var present = g.Where(s => s.Kind == SpanKind.Present).Aggregate(TimeSpan.Zero, (a, s) => a + Clip(s));
                    var last = g.Max(s => s.EndUtc);
                    var days = g.Select(s => Max(s.StartUtc, fromUtc).UtcDateTime.Date).Distinct().Count();
                    return new SignalUsage(g.Key, focused, present, last, days);
                })
                .ToList();
            return Task.FromResult<IReadOnlyList<SignalUsage>>(result);
        }
    }

    public Task SetPrivacyAsync(long signalId, PrivacyClass privacy, CancellationToken ct = default)
    {
        if (privacy == PrivacyClass.Private)
        {
            throw new ArgumentException("Użyj ScrubSignalAsync dla prywatnych sygnałów.", nameof(privacy));
        }

        lock (db.Sync)
        {
            var index = db.Signals.FindIndex(s => s.Id == signalId);
            if (index >= 0)
            {
                db.Signals[index] = db.Signals[index] with { Privacy = privacy };
            }

            return Task.CompletedTask;
        }
    }

    public Task ScrubSignalAsync(long signalId, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            if (db.Signals.Find(s => s.Id == signalId) is { } signal)
            {
                Collapse(signal, SignalKey.PrivatePlaceholder(signal.Source), "(prywatne)", PrivacyClass.Private);
            }

            return Task.CompletedTask;
        }
    }

    public Task<int> ExpireUnknownAsync(DateTimeOffset olderThanUtc, CancellationToken ct = default)
    {
        lock (db.Sync)
        {
            var expired = db.Signals
                .Where(s => s.Privacy == PrivacyClass.Unknown && s.LastSeenUtc < olderThanUtc && !s.Identity.IsPlaceholder)
                .ToList();
            foreach (var signal in expired)
            {
                Collapse(signal, SignalKey.ExpiredPlaceholder(signal.Source), "(wygasłe)", PrivacyClass.Unknown);
            }

            return Task.FromResult(expired.Count);
        }
    }

    private void Collapse(Signal signal, SignalKey placeholderKey, string displayName, PrivacyClass privacy)
    {
        var placeholder = FindSignal(placeholderKey);
        if (placeholder is null)
        {
            placeholder = new Signal
            {
                Id = db.NextId(),
                Identity = placeholderKey,
                DisplayName = displayName,
                Privacy = privacy,
                FirstSeenUtc = signal.FirstSeenUtc,
                LastSeenUtc = signal.LastSeenUtc,
            };
            db.Signals.Add(placeholder);
        }

        for (var i = 0; i < db.Spans.Count; i++)
        {
            if (db.Spans[i].SignalId == signal.Id)
            {
                db.Spans[i] = db.Spans[i] with { SignalId = placeholder.Id };
            }
        }

        MergeOpenSpans(placeholder.Id);
        db.Signals.Remove(signal);
        db.Labels.RemoveAll(l => l.SignalId == signal.Id);
        db.Assignments.RemoveAll(a => a.SignalId == signal.Id);
        db.Suggestions.RemoveAll(s => s.SignalId == signal.Id);
    }

    /// <summary>Keeps at most one open span per (signal, kind) after a re-point.</summary>
    private void MergeOpenSpans(long signalId)
    {
        foreach (var kind in new[] { SpanKind.Present, SpanKind.Focused })
        {
            var open = db.Spans.Where(s => s.SignalId == signalId && s.Kind == kind && db.OpenSpans.Contains(s.Id))
                .OrderBy(s => s.StartUtc).ToList();
            if (open.Count <= 1)
            {
                continue;
            }

            var keep = open[0] with { EndUtc = open.Max(s => s.EndUtc) };
            db.Spans[db.Spans.FindIndex(s => s.Id == keep.Id)] = keep;
            foreach (var extra in open.Skip(1))
            {
                db.Spans.RemoveAll(s => s.Id == extra.Id);
                db.OpenSpans.Remove(extra.Id);
            }
        }
    }

    private Signal Upsert(NormalizedSignal normalized, DateTimeOffset atUtc)
    {
        var index = db.Signals.FindIndex(s => s.Identity == normalized.Identity);
        if (index >= 0)
        {
            var existing = db.Signals[index];
            var merged = new Dictionary<string, string>(existing.Attributes);
            foreach (var (key, value) in normalized.Attributes)
            {
                if (AttrKeys.Persistable.Contains(key))
                {
                    merged[key] = value;
                }
            }

            var updated = existing with
            {
                DisplayName = normalized.DisplayName,
                Attributes = merged,
                LastSeenUtc = Max(existing.LastSeenUtc, atUtc),
            };
            db.Signals[index] = updated;
            return updated;
        }

        var created = new Signal
        {
            Id = db.NextId(),
            Identity = normalized.Identity,
            DisplayName = normalized.DisplayName,
            Privacy = normalized.Privacy,
            Attributes = normalized.Attributes
                .Where(kv => AttrKeys.Persistable.Contains(kv.Key))
                .ToDictionary(kv => kv.Key, kv => kv.Value),
            FirstSeenUtc = atUtc,
            LastSeenUtc = atUtc,
        };
        db.Signals.Add(created);
        return created;
    }

    private void TouchSignal(long signalId, DateTimeOffset atUtc)
    {
        var index = db.Signals.FindIndex(s => s.Id == signalId);
        if (index >= 0 && db.Signals[index].LastSeenUtc < atUtc)
        {
            db.Signals[index] = db.Signals[index] with { LastSeenUtc = atUtc };
        }
    }

    private Signal? FindSignal(SignalKey key) => db.Signals.Find(s => s.Identity == key);

    private int? FindOpen(long signalId, SpanKind kind)
    {
        var index = db.Spans.FindIndex(s => s.SignalId == signalId && s.Kind == kind && db.OpenSpans.Contains(s.Id));
        return index >= 0 ? index : null;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}

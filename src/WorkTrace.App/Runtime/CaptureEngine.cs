using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using WorkTrace.Core.Privacy;
using WorkTrace.Core.Tracking;

namespace WorkTrace.App.Runtime;

/// <summary>What one capture tick observed; drives the tray prompts. Carries no content.</summary>
/// <param name="PreviousAtUtc">Time of the previous tick of this process; null for the first one.</param>
/// <param name="Discontinuity">The tracker saw a time jump (sleep, hang) since the previous tick.</param>
public sealed record CaptureTick(
    DateTimeOffset AtUtc,
    SessionState State,
    DateTimeOffset? PreviousAtUtc,
    bool Discontinuity,
    TrackerSettings Settings);

/// <summary>
/// The capture pipeline (design: Collectors -> ISignalNormalizer -> ISpanTracker -> ITrackingStore), one step at a
/// time. <see cref="CaptureService"/> drives it on timers; tests drive it directly with fakes and a fake clock.
/// </summary>
/// <remarks>
/// Privacy: raw signals live in memory only. Titles and the raw-only command line / URL attributes pass through
/// <see cref="SecretRedactor"/> before the normalizer sees them (defence in depth: collectors already redact command
/// lines). In the Paused state no signal is normalized or stored at all. Nothing here logs content: only counts,
/// collector names and exception type names.
/// </remarks>
public sealed class CaptureEngine : IDisposable
{
    /// <summary>The gate rules and settings are re-read at least this often.</summary>
    public static readonly TimeSpan PolicyMaxAge = TimeSpan.FromMinutes(1);

    /// <summary>Failed deltas are retried in order; beyond this many the tracker is restarted.</summary>
    private const int MaxPendingDeltas = 1800;

    private const string WindowCollectorName = "windows";

    private readonly ISignalNormalizer _normalizer;
    private readonly ITrackingStore _store;
    private readonly IRuleStore _rules;
    private readonly ISettingsStore _settings;
    private readonly IAppControl _control;
    private readonly IForegroundProbe _probe;
    private readonly ISessionMonitor _monitor;
    private readonly IClock _clock;
    private readonly ILogger<CaptureEngine> _logger;
    private readonly SemaphoreSlim _tickGate = new(1, 1);
    private readonly Queue<SpanDelta> _pending = new();
    private readonly HashSet<SignalKey> _storedIdentities = [];
    private Dictionary<string, string> _redactCache = new(StringComparer.Ordinal);
    private Dictionary<string, string> _redactPrevious = new(StringComparer.Ordinal);

    private SpanTracker _tracker;
    private TimeSpan _trackerGap;
    // Fail closed: until the gate rules were loaded once, everything is recorded as the private placeholder.
    private PrivacyPolicy _policy = new([], PrivateMode: true);
    private TrackerSettings _current = new();
    private DateTimeOffset? _policyLoadedAt;
    private volatile bool _policyDirty = true;
    private nint _lastForeground;
    private DateTimeOffset? _lastTickAt;
    private SessionState _lastState = SessionState.Active;

    public CaptureEngine(
        IEnumerable<ICollector> collectors,
        IForegroundProbe probe,
        ISessionMonitor monitor,
        ISignalNormalizer normalizer,
        ITrackingStore store,
        IRuleStore rules,
        ISettingsStore settings,
        IAppControl control,
        IClock clock,
        ILogger<CaptureEngine> logger)
    {
        _probe = probe;
        _monitor = monitor;
        _normalizer = normalizer;
        _store = store;
        _rules = rules;
        _settings = settings;
        _control = control;
        _clock = clock;
        _logger = logger;
        Runners = [.. collectors
            .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .Select(c => new CollectorRunner(c, clock, logger))];
        _trackerGap = TimeSpan.FromSeconds(_current.MaxSnapshotGapSeconds);
        _tracker = new SpanTracker(_trackerGap);
        _control.Changed += OnAppChanged;
    }

    public IReadOnlyList<CollectorRunner> Runners { get; }

    public IForegroundProbe ForegroundProbe => _probe;

    /// <summary>Settings as of the last policy reload.</summary>
    public TrackerSettings CurrentSettings => _current;

    /// <summary>Session state recorded by the last tick.</summary>
    public SessionState LastState => _lastState;

    /// <summary>Raised after a stored delta introduced a signal not seen before by this process, or changed one.</summary>
    public event EventHandler? SignalsStored;

    /// <summary>Raised after every tick (also when storing failed).</summary>
    public event EventHandler<CaptureTick>? Ticked;

    public IReadOnlyList<CollectorHealth> Health()
    {
        var now = _clock.UtcNow;
        return [.. Runners.Select(r => r.Health(now))];
    }

    /// <summary>Forces a reload of gate rules, private mode and settings before the next tick.</summary>
    public void InvalidatePolicy() => _policyDirty = true;

    /// <summary>Runs every enabled collector once, concurrently, and waits for all (startup and tests).</summary>
    public async Task RunCollectorsAsync(CancellationToken ct = default)
    {
        await EnsurePolicyAsync(_clock.UtcNow, ct);
        var foreground = SafeForeground();
        await Task.WhenAll(Runners.Where(r => r.Enabled).Select(r => r.RunAsync(foreground, ct)));
    }

    /// <summary>One capture step: foreground, presence, cached signals, privacy gate, tracker, store.</summary>
    public async Task<SpanDelta> TickAsync(CancellationToken ct = default)
    {
        await _tickGate.WaitAsync(ct);
        try
        {
            return await TickCoreAsync(ct);
        }
        finally
        {
            _tickGate.Release();
        }
    }

    /// <summary>Stops every open span (shutdown) and stores the delta, after retrying anything pending.</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        await _tickGate.WaitAsync(ct);
        try
        {
            var delta = _tracker.Stop(_clock.UtcNow);
            _pending.Enqueue(delta);
            await FlushAsync(ct);
        }
        finally
        {
            _tickGate.Release();
        }
    }

    public void Dispose()
    {
        _control.Changed -= OnAppChanged;
        _tickGate.Dispose();
    }

    private async Task<SpanDelta> TickCoreAsync(CancellationToken ct)
    {
        var now = _clock.UtcNow;
        await EnsurePolicyAsync(now, ct);
        var settings = _current;

        var foreground = SafeForeground();
        var paused = _control.IsPausedAt(now);
        var state = paused ? SessionState.Paused : SafeState(settings);

        // Focus moved to another window: refresh the window collector now instead of waiting for its interval.
        if (!paused && foreground != _lastForeground
            && Runners.FirstOrDefault(r => r.Enabled && r.Name == WindowCollectorName) is { } windows)
        {
            await windows.RunAsync(foreground, ct);
        }

        _lastForeground = foreground;

        RecordSleep(now);

        IReadOnlyList<NormalizedSignal> signals = paused ? [] : Normalize(now);
        var delta = _tracker.Apply(new Snapshot(now, foreground, state, signals));
        _pending.Enqueue(delta);
        var stored = await FlushAsync(ct);

        var previous = _lastTickAt;
        _lastTickAt = now;
        _lastState = state;
        if (stored.Changed)
        {
            SignalsStored?.Invoke(this, EventArgs.Empty);
        }

        Ticked?.Invoke(this, new CaptureTick(now, state, previous, delta.Discontinuity, settings));
        return delta;
    }

    /// <summary>
    /// The process did not tick for longer than the snapshot gap: the machine slept (or hung). That time is recorded
    /// as <see cref="SessionState.Suspended"/> so it becomes a gap the user can assign, instead of a hole without any
    /// session state, which reports ignore. Time paused by the user stays a hole.
    /// </summary>
    private void RecordSleep(DateTimeOffset now)
    {
        if (_lastTickAt is not { } last || now - last <= _trackerGap || _lastState == SessionState.Paused)
        {
            return;
        }

        _pending.Enqueue(_tracker.Stop(last));
        _pending.Enqueue(new SpanDelta { AtUtc = last, State = SessionState.Suspended });
        _pending.Enqueue(new SpanDelta { AtUtc = now, State = SessionState.Suspended });
        _tracker = new SpanTracker(_trackerGap);
    }

    private List<NormalizedSignal> Normalize(DateTimeOffset now)
    {
        var result = new List<NormalizedSignal>();
        (_redactPrevious, _redactCache) = (_redactCache, _redactPrevious);
        _redactCache.Clear();
        foreach (var runner in Runners)
        {
            foreach (var raw in runner.Current(now))
            {
                NormalizedSignal? normalized;
                try
                {
                    normalized = _normalizer.Normalize(Redact(raw), _policy);
                }
                catch (Exception ex)
                {
                    _logger.Log(LogLevel.Warning, new EventId(120, "NormalizeFailed:" + runner.Name + ":" + ex.GetType().Name),
                        "Normalizing a {Collector} signal failed: {Error}", runner.Name, ex.GetType().Name);
                    continue;
                }

                if (normalized is not null)
                {
                    result.Add(normalized);
                }
            }
        }

        return result;
    }

    private RawSignal Redact(RawSignal raw)
    {
        var title = RedactText(raw.Title);
        var attributes = raw.Attributes;
        if (attributes.ContainsKey(AttrKeys.CommandLine) || attributes.ContainsKey(AttrKeys.Url))
        {
            var copy = new Dictionary<string, string>(attributes.Count, StringComparer.Ordinal);
            foreach (var (key, value) in attributes)
            {
                copy[key] = key is AttrKeys.CommandLine or AttrKeys.Url ? RedactText(value) : value;
            }

            attributes = copy;
        }

        return ReferenceEquals(title, raw.Title) && ReferenceEquals(attributes, raw.Attributes)
            ? raw
            : raw with { Title = title, Attributes = attributes };
    }

    /// <summary>Redaction is idempotent and pure, so results are cached across consecutive ticks.</summary>
    private string RedactText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        if (_redactCache.TryGetValue(text, out var cached) || _redactPrevious.TryGetValue(text, out cached))
        {
            _redactCache[text] = cached;
            return cached;
        }

        var redacted = SecretRedactor.RedactCommandLine(text);
        if (string.Equals(redacted, text, StringComparison.Ordinal))
        {
            redacted = text;
        }

        _redactCache[text] = redacted;
        return redacted;
    }

    /// <summary>Stores pending deltas in order; on failure keeps them for the next tick (the store applies each atomically).</summary>
    private async Task<(bool Ok, bool Changed)> FlushAsync(CancellationToken ct)
    {
        var changed = false;
        while (_pending.TryPeek(out var delta))
        {
            try
            {
                await _store.ApplyAsync(delta, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Log(LogLevel.Warning, new EventId(130, "StoreFailed:" + ex.GetType().Name),
                    "Storing a capture step failed ({Pending} pending): {Error}", _pending.Count, ex.GetType().Name);
                if (_pending.Count > MaxPendingDeltas)
                {
                    // The store has been unavailable for a long time: start over rather than grow without bound.
                    _pending.Clear();
                    _tracker = new SpanTracker(_trackerGap);
                }

                return (false, changed);
            }

            _pending.Dequeue();
            if (delta.AttributeUpdates.Count > 0)
            {
                changed = true;
            }

            foreach (var start in delta.Started)
            {
                if (_storedIdentities.Add(start.Signal.Identity))
                {
                    changed = true;
                }
            }
        }

        return (true, changed);
    }

    private async Task EnsurePolicyAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (!_policyDirty && _policyLoadedAt is { } at && now - at < PolicyMaxAge && now >= at)
        {
            return;
        }

        try
        {
            _policyDirty = false;
            var settings = await _settings.GetAsync(ct);
            var gate = (await _rules.GetAllAsync(ct))
                .Where(r => r.Enabled && r.Action is RuleAction.MarkPrivate or RuleAction.Ignore or RuleAction.MarkBusiness)
                .ToList();
            _policy = new PrivacyPolicy(gate, settings.PrivateMode || _control.Status.PrivateMode);
            _current = settings;
            _policyLoadedAt = now;

            var disabled = settings.DisabledCollectors.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var runner in Runners)
            {
                runner.Enabled = !disabled.Contains(runner.Name);
                if (!runner.Enabled)
                {
                    runner.Clear();
                }
            }

            var gap = TimeSpan.FromSeconds(Math.Max(1, settings.MaxSnapshotGapSeconds));
            if (gap != _trackerGap)
            {
                // A new limit needs a new tracker: close the current spans cleanly first.
                _pending.Enqueue(_tracker.Stop(now));
                _trackerGap = gap;
                _tracker = new SpanTracker(gap);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Keep the previous policy; retry on the next tick. Private mode is still honoured from the app state.
            _policyDirty = true;
            _policy = _policy with { PrivateMode = _policy.PrivateMode || _control.Status.PrivateMode };
            _logger.Log(LogLevel.Warning, new EventId(140, "PolicyLoadFailed:" + ex.GetType().Name),
                "Loading the privacy policy failed: {Error}", ex.GetType().Name);
        }
    }

    private void OnAppChanged(object? sender, AppChangedEventArgs e)
    {
        if ((e.Change & (AppChange.Data | AppChange.Settings | AppChange.PrivateMode)) != 0)
        {
            _policyDirty = true;
        }
    }

    private nint SafeForeground()
    {
        try
        {
            return _probe.GetForegroundWindow();
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Debug, new EventId(150, "ProbeFailed:" + ex.GetType().Name), "Foreground probe failed: {Error}", ex.GetType().Name);
            return 0;
        }
    }

    private SessionState SafeState(TrackerSettings settings)
    {
        try
        {
            var state = _monitor.GetState(TimeSpan.FromSeconds(Math.Max(1, settings.IdleThresholdSeconds)));
            return state == SessionState.Paused ? SessionState.Active : state;
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Debug, new EventId(151, "SessionMonitorFailed:" + ex.GetType().Name), "Session monitor failed: {Error}", ex.GetType().Name);
            return SessionState.Active;
        }
    }
}

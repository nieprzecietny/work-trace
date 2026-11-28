using System.Diagnostics;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Runtime;

/// <summary>In-memory health of one collector, for the diagnostics section. Never holds content.</summary>
/// <param name="LastFailure">Exception type name of the last failure ("TimeoutException" for a timeout).</param>
public sealed record CollectorHealth(
    string Name,
    bool Enabled,
    TimeSpan Interval,
    TimeSpan Timeout,
    int Runs,
    int Failures,
    DateTimeOffset? LastRunUtc,
    TimeSpan? LastDuration,
    int LastSignalCount,
    DateTimeOffset? LastSuccessUtc,
    string? LastFailure,
    DateTimeOffset? LastFailureUtc,
    bool IsStale);

/// <summary>
/// Runs one collector in isolation: never concurrently with itself, bounded by its own <see cref="ICollector.Timeout"/>,
/// on a pool thread (a collector that blocks synchronously cannot stall the caller), and never throwing. The last
/// good result is kept and served until it is clearly stale, so one slow or failed run does not fragment spans.
/// </summary>
public sealed class CollectorRunner
{
    /// <summary>A result older than this many intervals (plus the timeout) is no longer served.</summary>
    public const int StaleAfterIntervals = 3;

    private readonly IClock _clock;
    private readonly ILogger _logger;
    private readonly Lock _sync = new();
    private Task? _inflight;
    private Task? _abandoned;
    private IReadOnlyList<RawSignal> _lastGood = [];
    private DateTimeOffset? _lastGoodAt;
    private int _runs;
    private int _failures;
    private DateTimeOffset? _lastRun;
    private TimeSpan? _lastDuration;
    private string? _lastFailure;
    private DateTimeOffset? _lastFailureAt;
    private bool _failing;

    public CollectorRunner(ICollector collector, IClock clock, ILogger logger)
    {
        Collector = collector;
        _clock = clock;
        _logger = logger;
        Name = collector.Name;
        Interval = collector.Interval > TimeSpan.Zero ? collector.Interval : TimeSpan.FromSeconds(5);
        Timeout = collector.Timeout > TimeSpan.Zero ? collector.Timeout : TimeSpan.FromSeconds(5);
        StaleAfter = (Interval * StaleAfterIntervals) + Timeout;
    }

    public ICollector Collector { get; }

    public string Name { get; }

    public TimeSpan Interval { get; }

    public TimeSpan Timeout { get; }

    public TimeSpan StaleAfter { get; }

    /// <summary>Set by the engine from <see cref="TrackerSettings.DisabledCollectors"/>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Runs the collector once, or returns the run already in flight. Completes within <see cref="Timeout"/> (plus
    /// scheduling) even when the collector ignores cancellation; such a collector is not called again until its
    /// abandoned call has finished.
    /// </summary>
    public Task RunAsync(nint foregroundWindow, CancellationToken ct)
    {
        lock (_sync)
        {
            if (_inflight is { IsCompleted: false } running)
            {
                return running;
            }

            _inflight = RunCoreAsync(foregroundWindow, ct);
            return _inflight;
        }
    }

    /// <summary>The last good result while it is fresh; empty when disabled, stale or never collected.</summary>
    public IReadOnlyList<RawSignal> Current(DateTimeOffset nowUtc)
    {
        lock (_sync)
        {
            if (!Enabled || _lastGoodAt is not { } at || nowUtc - at > StaleAfter)
            {
                return [];
            }

            return _lastGood;
        }
    }

    /// <summary>Drops the cached result (collector switched off).</summary>
    public void Clear()
    {
        lock (_sync)
        {
            _lastGood = [];
            _lastGoodAt = null;
        }
    }

    public CollectorHealth Health(DateTimeOffset nowUtc)
    {
        lock (_sync)
        {
            return new CollectorHealth(
                Name, Enabled, Interval, Timeout, _runs, _failures, _lastRun, _lastDuration,
                _lastGoodAt is null ? 0 : _lastGood.Count, _lastGoodAt, _lastFailure, _lastFailureAt,
                IsStale: _lastGoodAt is not { } at || nowUtc - at > StaleAfter);
        }
    }

    private async Task RunCoreAsync(nint foregroundWindow, CancellationToken ct)
    {
        await Task.Yield();
        lock (_sync)
        {
            if (_abandoned is { IsCompleted: false })
            {
                // The previous call never returned; do not pile up threads behind it.
                Fail("TimeoutException", count: false);
                return;
            }

            _abandoned = null;
        }

        var started = _clock.UtcNow;
        var watch = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        var context = new CollectContext(started, foregroundWindow);
        var token = cts.Token;
        var call = Task.Run(() => Collector.CollectAsync(context, token), CancellationToken.None);
        try
        {
            var result = await call.WaitAsync(Timeout, ct).ConfigureAwait(false);
            watch.Stop();
            lock (_sync)
            {
                _runs++;
                _lastRun = started;
                _lastDuration = watch.Elapsed;
                _lastGood = result ?? [];
                _lastGoodAt = _clock.UtcNow;
                _failing = false;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown.
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            Abandon(call);
            Finish(started, watch);
            Fail("TimeoutException", count: true);
        }
        catch (Exception ex)
        {
            Finish(started, watch);
            Fail(ex.GetType().Name, count: true);
        }
    }

    private void Abandon(Task call)
    {
        // Observe a later fault so it never surfaces as an unobserved task exception.
        _ = call.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        lock (_sync)
        {
            _abandoned = call;
        }
    }

    private void Finish(DateTimeOffset started, Stopwatch watch)
    {
        watch.Stop();
        lock (_sync)
        {
            _runs++;
            _lastRun = started;
            _lastDuration = watch.Elapsed;
        }
    }

    private void Fail(string typeName, bool count)
    {
        bool first;
        lock (_sync)
        {
            if (count)
            {
                _failures++;
            }

            first = !_failing;
            _failing = true;
            _lastFailure = typeName;
            _lastFailureAt = _clock.UtcNow;
        }

        // Once per failure streak, so a collector failing every interval does not flood the log.
        if (count && first)
        {
            // Collector name and exception type only: messages may quote window content.
            _logger.Log(LogLevel.Warning, new EventId(110, "CollectorFailed:" + Name + ":" + typeName), "Collector {Collector} failed: {Error}", Name, typeName);
        }
    }
}

using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Runtime;

/// <summary>Outcome of one learning run (counts only).</summary>
public sealed record LearningOutcome(int Examples, TrainingReport Training, int Proposed, int Stored);

/// <summary>
/// Background learning (design section 5): training examples from Business signals with an unscoped label or a rule
/// hit, training off the request path, rule mining and context propagation (suggestions only, stored with
/// <see cref="ISuggestionStore.AddIfNewAsync"/>), then a classification refresh so the new model applies.
/// AssignGroup suggestions are never created: groups are computed live by the triage page.
/// </summary>
public sealed class LearningJob(
    ITrackingStore tracking,
    IAssignmentStore assignments,
    IRuleStore rules,
    ISuggestionStore suggestions,
    ISettingsStore settings,
    ISignalFeaturizer featurizer,
    ITopicClassifier classifier,
    IRuleMiner miner,
    IContextPropagator propagator,
    IClassificationRefresher refresher,
    IServiceProvider services)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<LearningOutcome> RunAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            // Labels or rules may have changed since the last pass: start from current assignments.
            await refresher.RefreshAsync(ct);

            var current = await settings.GetAsync(ct);
            var signals = await tracking.GetAllSignalsAsync(ct);
            var byId = signals.ToDictionary(s => s.Id);
            var context = await ClassificationRefresher.ContextTokensAsync(tracking, services, signals, ct);
            var all = await assignments.GetAllAsync(ct);

            var confirmed = all
                .Where(a => !a.IsScoped
                    && a.Disposition == Disposition.Topic
                    && a.TopicId is not null
                    && a.Method is AssignmentMethod.Label or AssignmentMethod.Rule
                    && byId.TryGetValue(a.SignalId, out var s)
                    && s.Privacy == PrivacyClass.Business
                    && !s.Identity.IsPlaceholder)
                .ToList();

            var features = confirmed.ToDictionary(
                a => a.SignalId,
                a => featurizer.Build(byId[a.SignalId], context.TryGetValue(a.SignalId, out var tokens) ? tokens : null));
            var examples = confirmed.Select(a => new TrainingExample(features[a.SignalId], a.TopicId!.Value)).ToList();

            // CPU-bound: never on the caller's (request or timer) thread.
            var report = await Task.Run(() => classifier.Train(examples, current), ct);

            var proposed = new List<Suggestion>();
            proposed.AddRange(miner.Mine(new MiningInput
            {
                Features = features,
                Confirmed = confirmed,
                ExistingRules = await rules.GetAllAsync(ct),
                Settings = current,
            }));

            var now = (services.GetService<IClock>() ?? new SystemClock()).UtcNow;
            proposed.AddRange(propagator.Propose(new PropagationInput
            {
                Signals = signals,
                Assignments = all,
                Spans = await tracking.GetSpansAsync(now - ClassificationRefresher.ContextWindow, now + TimeSpan.FromMinutes(1), ct),
                Settings = current,
            }));

            var stored = 0;
            foreach (var suggestion in proposed.Where(s => s.Kind != SuggestionKind.AssignGroup))
            {
                if (await suggestions.AddIfNewAsync(suggestion, ct))
                {
                    stored++;
                }
            }

            await refresher.RefreshAsync(ct);
            return new LearningOutcome(examples.Count, report, proposed.Count, stored);
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>Retention (design section 2.4): untriaged Unknown signals collapse after <c>UnknownRetentionDays</c>.</summary>
public sealed class RetentionJob(ITrackingStore tracking, ISettingsStore settings, IClassificationRefresher refresher, IClock clock)
{
    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var days = Math.Max(1, (await settings.GetAsync(ct)).UnknownRetentionDays);
        var count = await tracking.ExpireUnknownAsync(clock.UtcNow - TimeSpan.FromDays(days), ct);
        if (count > 0)
        {
            await refresher.RefreshAsync(ct);
        }

        return count;
    }
}

/// <summary>
/// Schedules the background jobs:
/// classification after the capture loop stored new signals (at most every <see cref="SignalRefreshInterval"/>)
/// and promptly after <see cref="AppChange.Data"/>; learning <see cref="LearningDebounce"/> after the last data change
/// and once a day; retention at startup and once a day (real mode only).
/// </summary>
public sealed class BackgroundJobScheduler : BackgroundService
{
    public static readonly TimeSpan SignalRefreshInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DataRefreshDebounce = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan LearningDebounce = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan FirstDailyRun = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Daily = TimeSpan.FromDays(1);

    private readonly IClassificationRefresher _refresher;
    private readonly LearningJob _learning;
    private readonly RetentionJob? _retention;
    private readonly IAppControl _control;
    private readonly CaptureEngine? _capture;
    private readonly ILogger<BackgroundJobScheduler> _logger;
    private readonly SemaphoreSlim _wake = new(0);
    private readonly Lock _sync = new();

    private bool _signalsDirty;
    private DateTimeOffset? _dataRefreshDue;
    private DateTimeOffset? _learningDue;
    private DateTimeOffset _nextDaily;
    private DateTimeOffset _lastSignalRefresh = DateTimeOffset.MinValue;

    public BackgroundJobScheduler(
        IClassificationRefresher refresher,
        LearningJob learning,
        IAppControl control,
        ILogger<BackgroundJobScheduler> logger,
        IServiceProvider services)
    {
        _refresher = refresher;
        _learning = learning;
        _control = control;
        _logger = logger;
        _retention = services.GetService<RetentionJob>();
        _capture = services.GetService<CaptureEngine>();
        _nextDaily = DateTimeOffset.UtcNow + FirstDailyRun;
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _control.Changed += OnChanged;
        if (_capture is not null)
        {
            _capture.SignalsStored += OnSignalsStored;
        }

        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _control.Changed -= OnChanged;
        if (_capture is not null)
        {
            _capture.SignalsStored -= OnSignalsStored;
        }

        await base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        if (_retention is not null)
        {
            await RunSafeAsync("Retention", () => _retention.RunAsync(stoppingToken));
        }

        // Materialize assignments once at startup (rules or the model may have changed since the last run).
        await RunSafeAsync("Classification", () => _refresher.RefreshAsync(stoppingToken));

        while (!stoppingToken.IsCancellationRequested)
        {
            var now = DateTimeOffset.UtcNow;
            bool refresh = false, learn = false, daily = false;
            DateTimeOffset next;
            lock (_sync)
            {
                if (_dataRefreshDue is { } due && now >= due)
                {
                    refresh = true;
                    _dataRefreshDue = null;
                    _signalsDirty = false;
                }
                else if (_signalsDirty && now - _lastSignalRefresh >= SignalRefreshInterval)
                {
                    refresh = true;
                    _signalsDirty = false;
                }

                if (_learningDue is { } learnDue && now >= learnDue)
                {
                    learn = true;
                    _learningDue = null;
                }

                if (now >= _nextDaily)
                {
                    daily = true;
                    learn = true;
                    _nextDaily = now + Daily;
                }

                next = _nextDaily;
                if (_dataRefreshDue is { } d && d < next)
                {
                    next = d;
                }

                if (_signalsDirty && _lastSignalRefresh + SignalRefreshInterval < next)
                {
                    next = _lastSignalRefresh + SignalRefreshInterval;
                }

                if (_learningDue is { } l && l < next)
                {
                    next = l;
                }
            }

            if (daily && _retention is not null)
            {
                await RunSafeAsync("Retention", () => _retention.RunAsync(stoppingToken));
            }

            if (learn)
            {
                // Learning ends with a refresh, so a pending one is covered.
                await RunSafeAsync("Learning", () => _learning.RunAsync(stoppingToken));
                _lastSignalRefresh = DateTimeOffset.UtcNow;
                continue;
            }

            if (refresh)
            {
                await RunSafeAsync("Classification", () => _refresher.RefreshAsync(stoppingToken));
                _lastSignalRefresh = DateTimeOffset.UtcNow;
                continue;
            }

            var wait = next - DateTimeOffset.UtcNow;
            if (wait < TimeSpan.FromMilliseconds(50))
            {
                wait = TimeSpan.FromMilliseconds(50);
            }

            try
            {
                await _wake.WaitAsync(wait, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void OnSignalsStored(object? sender, EventArgs e)
    {
        lock (_sync)
        {
            _signalsDirty = true;
        }

        _wake.Release();
    }

    private void OnChanged(object? sender, AppChangedEventArgs e)
    {
        if (!e.Change.HasFlag(AppChange.Data) && !e.Change.HasFlag(AppChange.Settings))
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        lock (_sync)
        {
            _dataRefreshDue ??= now + DataRefreshDebounce;
            if (e.Change.HasFlag(AppChange.Data))
            {
                _learningDue = now + LearningDebounce;
            }
        }

        _wake.Release();
    }

    private async Task RunSafeAsync(string job, Func<Task> run)
    {
        try
        {
            await run();
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Warning, new EventId(300, "JobFailed:" + job + ":" + ex.GetType().Name), "Background job {Job} failed: {Error}", job, ex.GetType().Name);
        }
    }
}

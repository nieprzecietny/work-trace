using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Services;

/// <summary>Default <see cref="IAppControl"/>: pause is held in memory, everything else lives in the stores.</summary>
public sealed class AppControlService : IAppControl, IDisposable
{
    private static readonly TimeSpan RecentWindow = TimeSpan.FromDays(30);

    private readonly ITopicStore _topics;
    private readonly IManualEntryStore _manual;
    private readonly IPinStore _pins;
    private readonly ISettingsStore _settings;
    private readonly IClock _clock;
    private readonly bool _isDemo;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _pauseLock = new();
    private readonly Timer? _timer;

    private volatile AppStatus _status;
    private bool _paused;
    private DateTimeOffset? _pausedUntil;

    public AppControlService(
        ITopicStore topics,
        IManualEntryStore manual,
        IPinStore pins,
        ISettingsStore settings,
        IClock clock,
        AppMode mode,
        bool startTimer = true)
    {
        _topics = topics;
        _manual = manual;
        _pins = pins;
        _settings = settings;
        _clock = clock;
        _isDemo = mode.IsDemo;
        _status = AppStatus.Initial(_isDemo);
        if (startTimer)
        {
            _timer = new Timer(_ => _ = SafeTickAsync(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
        }
    }

    public AppStatus Status => _status;

    public event EventHandler<AppChangedEventArgs>? Changed;

    public Task InitializeAsync(CancellationToken ct = default) =>
        RefreshAndRaiseAsync(AppChange.ManualTimer | AppChange.Pins | AppChange.PrivateMode, raise: false, ct);

    public bool IsPausedAt(DateTimeOffset atUtc)
    {
        lock (_pauseLock)
        {
            return _paused && (_pausedUntil is null || atUtc < _pausedUntil);
        }
    }

    public Task PauseAsync(TimeSpan? duration, CancellationToken ct = default)
    {
        if (duration is { } d && d <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration));
        }

        lock (_pauseLock)
        {
            _paused = true;
            _pausedUntil = duration is { } span ? _clock.UtcNow + span : null;
        }

        return RefreshAndRaiseAsync(AppChange.Pause, raise: true, ct);
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        lock (_pauseLock)
        {
            _paused = false;
            _pausedUntil = null;
        }

        return RefreshAndRaiseAsync(AppChange.Pause, raise: true, ct);
    }

    public async Task SetPrivateModeAsync(bool enabled, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var settings = await _settings.GetAsync(ct);
            if (settings.PrivateMode != enabled)
            {
                await _settings.SaveAsync(settings with { PrivateMode = enabled }, ct);
            }
        }
        finally
        {
            _gate.Release();
        }

        await RefreshAndRaiseAsync(AppChange.PrivateMode, raise: true, ct);
    }

    public async Task<ManualEntry> StartTimerAsync(long topicId, string? activity, string? note, CancellationToken ct = default)
    {
        ManualEntry created;
        await _gate.WaitAsync(ct);
        try
        {
            _ = await _topics.FindAsync(topicId, ct) ?? throw new ArgumentException("Nieznany temat.", nameof(topicId));
            var now = _clock.UtcNow;
            var settings = await _settings.GetAsync(ct);
            if (await _manual.GetRunningAsync(ct) is { } running)
            {
                await _manual.UpdateAsync(running with { EndUtc = CappedEnd(running, now, settings) }, ct);
            }

            created = await _manual.CreateAsync(new ManualEntry
            {
                TopicId = topicId,
                StartUtc = now,
                EndUtc = null,
                Activity = Normalize(activity),
                Note = Normalize(note),
                Origin = ManualEntryOrigin.Timer,
            }, ct);
        }
        finally
        {
            _gate.Release();
        }

        await RefreshAndRaiseAsync(AppChange.ManualTimer, raise: true, ct);
        return created;
    }

    public async Task<ManualEntry?> StopTimerAsync(CancellationToken ct = default)
    {
        ManualEntry? stopped = null;
        await _gate.WaitAsync(ct);
        try
        {
            if (await _manual.GetRunningAsync(ct) is { } running)
            {
                var settings = await _settings.GetAsync(ct);
                stopped = running with { EndUtc = CappedEnd(running, _clock.UtcNow, settings) };
                await _manual.UpdateAsync(stopped, ct);
            }
        }
        finally
        {
            _gate.Release();
        }

        await RefreshAndRaiseAsync(AppChange.ManualTimer, raise: true, ct);
        return stopped;
    }

    public async Task<Pin> PinAsync(long topicId, string? note = null, CancellationToken ct = default)
    {
        Pin pin;
        await _gate.WaitAsync(ct);
        try
        {
            _ = await _topics.FindAsync(topicId, ct) ?? throw new ArgumentException("Nieznany temat.", nameof(topicId));
            pin = await _pins.StartAsync(topicId, Normalize(note), _clock.UtcNow, ct);
        }
        finally
        {
            _gate.Release();
        }

        await RefreshAndRaiseAsync(AppChange.Pins, raise: true, ct);
        return pin;
    }

    public async Task UnpinAsync(long topicId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = _clock.UtcNow;
            foreach (var pin in await _pins.GetActiveAsync(ct))
            {
                if (pin.TopicId == topicId)
                {
                    await _pins.StopAsync(pin.Id, now < pin.StartUtc ? pin.StartUtc : now, ct);
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        await RefreshAndRaiseAsync(AppChange.Pins, raise: true, ct);
    }

    public async Task<IReadOnlyList<Topic>> GetRecentTopicsAsync(int count, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var lastUse = new Dictionary<long, DateTimeOffset>();
        void Touch(long? id, DateTimeOffset at)
        {
            if (id is { } topicId && (!lastUse.TryGetValue(topicId, out var seen) || at > seen))
            {
                lastUse[topicId] = at;
            }
        }

        foreach (var entry in await _manual.GetAsync(now - RecentWindow, now + TimeSpan.FromMinutes(1), ct))
        {
            Touch(entry.TopicId, entry.EndUtc ?? now);
        }

        foreach (var pin in await _pins.GetAsync(now - RecentWindow, now + TimeSpan.FromMinutes(1), ct))
        {
            Touch(pin.TopicId, pin.EndUtc ?? now);
        }

        var topics = (await _topics.GetAllAsync(ct)).Where(t => !t.Archived).ToDictionary(t => t.Id);
        return [.. lastUse
            .Where(kv => topics.ContainsKey(kv.Key))
            .OrderByDescending(kv => kv.Value)
            .Take(Math.Max(0, count))
            .Select(kv => topics[kv.Key])];
    }

    public Task NotifyChangedAsync(AppChange change, CancellationToken ct = default) =>
        RefreshAndRaiseAsync(change, raise: true, ct);

    public async Task TickAsync(CancellationToken ct = default)
    {
        var change = AppChange.None;
        var now = _clock.UtcNow;
        lock (_pauseLock)
        {
            if (_paused && _pausedUntil is { } until && now >= until)
            {
                _paused = false;
                _pausedUntil = null;
                change |= AppChange.Pause;
            }
        }

        await _gate.WaitAsync(ct);
        try
        {
            var settings = await _settings.GetAsync(ct);
            if (await _manual.GetRunningAsync(ct) is { } running
                && settings.ManualTimerMaxHours > 0
                && now >= running.StartUtc + TimeSpan.FromHours(settings.ManualTimerMaxHours))
            {
                await _manual.UpdateAsync(running with { EndUtc = CappedEnd(running, now, settings) }, ct);
                change |= AppChange.ManualTimer;
            }

            if (settings.PinMaxMinutes > 0)
            {
                var max = TimeSpan.FromMinutes(settings.PinMaxMinutes);
                foreach (var pin in await _pins.GetActiveAsync(ct))
                {
                    if (now >= pin.StartUtc + max)
                    {
                        await _pins.StopAsync(pin.Id, pin.StartUtc + max, ct);
                        change |= AppChange.Pins;
                    }
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        if (change != AppChange.None)
        {
            await RefreshAndRaiseAsync(change, raise: true, ct);
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
    }

    private async Task SafeTickAsync()
    {
        try
        {
            await TickAsync();
        }
        catch (Exception)
        {
            // Housekeeping must never take the process down; the next tick retries.
        }
    }

    private async Task RefreshAndRaiseAsync(AppChange change, bool raise, CancellationToken ct)
    {
        var settings = await _settings.GetAsync(ct);
        var running = await _manual.GetRunningAsync(ct);
        var pins = await _pins.GetActiveAsync(ct);
        var runningTopic = running?.TopicId is { } id ? await _topics.FindAsync(id, ct) : null;
        bool paused;
        DateTimeOffset? until;
        lock (_pauseLock)
        {
            paused = _paused && (_pausedUntil is null || _clock.UtcNow < _pausedUntil);
            until = paused ? _pausedUntil : null;
        }

        _status = new AppStatus(paused, until, settings.PrivateMode, running, runningTopic, pins, _isDemo);
        if (raise)
        {
            Changed?.Invoke(this, new AppChangedEventArgs(change));
        }
    }

    private static DateTimeOffset CappedEnd(ManualEntry running, DateTimeOffset now, TrackerSettings settings)
    {
        var end = now;
        if (settings.ManualTimerMaxHours > 0)
        {
            var cap = running.StartUtc + TimeSpan.FromHours(settings.ManualTimerMaxHours);
            if (end > cap)
            {
                end = cap;
            }
        }

        return end < running.StartUtc ? running.StartUtc : end;
    }

    private static string? Normalize(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

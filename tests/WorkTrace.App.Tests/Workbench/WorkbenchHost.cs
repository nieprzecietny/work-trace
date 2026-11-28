using System.Collections.Frozen;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using WorkTrace.App.Reports;
using WorkTrace.App.Services;
using WorkTrace.App.Workbench;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Allocation;
using WorkTrace.Core.Model;
using WorkTrace.Core.Signals;
using WorkTrace.Core.Tracking;
using WorkTrace.Data;
using WorkTrace.Learning;

namespace WorkTrace.App.Tests.Workbench;

internal sealed class WorkbenchClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset UtcNow { get; set; } = now;
}

/// <summary>
/// The real stores (SQLite in a temp file), engines, pipeline and learning components plus the workbench services.
/// Synthetic data only (acme, globex, initech) and only through the store interfaces.
/// </summary>
internal sealed class WorkbenchHost : IAsyncDisposable
{
    /// <summary>Fixed zone (UTC+1, no DST) so day boundaries do not depend on the machine.</summary>
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("wb+1", TimeSpan.FromHours(1), "wb+1", "wb+1");

    /// <summary>Local midnight of the test day 2026-03-02 (UTC+1).</summary>
    public static readonly DateOnly Day = new(2026, 3, 2);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "worktrace-workbench-tests", Guid.NewGuid().ToString("N"));
    private readonly ServiceProvider _provider;
    private SpanTracker _tracker = new(TimeSpan.FromDays(1));
    private nint _nextHandle = 100;

    private WorkbenchHost(DateTimeOffset now)
    {
        Directory.CreateDirectory(_directory);
        DatabasePath = Path.Combine(_directory, "wb.db");
        Clock = new WorkbenchClock(now);

        var services = new ServiceCollection();
        services.AddSingleton<IClock>(Clock);
        services.AddWorkTraceData(DatabasePath);
        services.AddWorkTraceAllocation();
        services.AddWorkTraceSignals();
        services.AddWorkTraceLearning(Path.Combine(_directory, "model"));
        services.AddSingleton(new AppMode(false, true));
        services.AddSingleton(sp => new AppControlService(
            sp.GetRequiredService<ITopicStore>(), sp.GetRequiredService<IManualEntryStore>(), sp.GetRequiredService<IPinStore>(),
            sp.GetRequiredService<ISettingsStore>(), Clock, sp.GetRequiredService<AppMode>(), startTimer: false));
        services.AddSingleton<IAppControl>(sp => sp.GetRequiredService<AppControlService>());
        services.AddSingleton<IReportService>(sp => new ReportService(
            sp.GetRequiredService<ITrackingStore>(), sp.GetRequiredService<ITopicStore>(), sp.GetRequiredService<IAssignmentStore>(),
            sp.GetRequiredService<IPinStore>(), sp.GetRequiredService<IManualEntryStore>(), sp.GetRequiredService<ISettingsStore>(),
            sp.GetRequiredService<IAllocationEngine>(), sp.GetRequiredService<IAllocationSummarizer>(), Clock, Zone));
        services.AddSingleton<IClassificationRefresher, ClassificationRefresher>();
        services.AddWorkTraceWorkbench();
        _provider = services.BuildServiceProvider();
    }

    public static async Task<WorkbenchHost> CreateAsync(DateTimeOffset? now = null)
    {
        var host = new WorkbenchHost(now ?? Local(Day, 18, 0));
        await host.Get<IStorageInitializer>().InitializeAsync();
        await host.Control.InitializeAsync();
        host.Control.Changed += (_, e) => host.Changes.Add(e.Change);
        return host;
    }

    public string DatabasePath { get; }
    public WorkbenchClock Clock { get; }
    public List<AppChange> Changes { get; } = [];

    public T Get<T>()
        where T : notnull => _provider.GetRequiredService<T>();

    public ITrackingStore Tracking => Get<ITrackingStore>();
    public ITopicStore Topics => Get<ITopicStore>();
    public ILabelStore Labels => Get<ILabelStore>();
    public IRuleStore Rules => Get<IRuleStore>();
    public IAssignmentStore Assignments => Get<IAssignmentStore>();
    public ISuggestionStore Suggestions => Get<ISuggestionStore>();
    public IManualEntryStore Manual => Get<IManualEntryStore>();
    public ISettingsStore Settings => Get<ISettingsStore>();
    public IAppControl Control => Get<IAppControl>();
    public IReportService Reports => Get<IReportService>();
    public IClassificationRefresher Refresher => Get<IClassificationRefresher>();
    public ITriageService Triage => Get<ITriageService>();
    public ISuggestionService SuggestionService => Get<ISuggestionService>();
    public IGapService Gaps => Get<IGapService>();
    public ITodayService Today => Get<ITodayService>();
    public IWorkbenchCounters Counters => Get<IWorkbenchCounters>();

    /// <summary>UTC instant of a local wall-clock time on <paramref name="day"/> in <see cref="Zone"/>.</summary>
    public static DateTimeOffset Local(DateOnly day, int hour, int minute) =>
        new DateTimeOffset(day.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(1)).ToUniversalTime();

    public static DateTimeOffset At(int hour, int minute) => Local(Day, hour, minute);

    public Task<Topic> TopicAsync(string name, long? parent = null) => Topics.CreateAsync(new Topic { Name = name, ParentId = parent });

    public static NormalizedSignal Window(string process, string title, PrivacyClass privacy = PrivacyClass.Business) => new()
    {
        Identity = new SignalKey(SignalSource.Window, process, title),
        DisplayName = title,
        Privacy = privacy,
    };

    public static NormalizedSignal Tab(string domain, string title, PrivacyClass privacy = PrivacyClass.Unknown) => new()
    {
        Identity = new SignalKey(SignalSource.BrowserTab, "browser", $"{domain}|{title}"),
        DisplayName = title,
        Privacy = privacy,
        Attributes = new Dictionary<string, string> { [AttrKeys.Domain] = domain }.ToFrozenDictionary(),
    };

    public static NormalizedSignal Ssh(string host, PrivacyClass privacy = PrivacyClass.Business) => new()
    {
        Identity = new SignalKey(SignalSource.Ssh, "putty", host),
        DisplayName = $"ops@{host}",
        Privacy = privacy,
        Attributes = new Dictionary<string, string> { [AttrKeys.Host] = host }.ToFrozenDictionary(),
    };

    /// <summary>
    /// Feeds the tracker one snapshot in which <paramref name="focused"/> is the foreground (null: nothing focused)
    /// and <paramref name="background"/> are present, and applies the delta to the store.
    /// </summary>
    public async Task SnapAsync(DateTimeOffset at, SessionState state, NormalizedSignal? focused, params NormalizedSignal[] background)
    {
        var handle = _nextHandle++;
        var signals = new List<NormalizedSignal>();
        if (focused is not null)
        {
            signals.Add(focused with { WindowHandle = handle, IsActiveInWindow = true });
        }

        signals.AddRange(background.Select(b => b with { WindowHandle = 1, IsActiveInWindow = true }));
        await Tracking.ApplyAsync(_tracker.Apply(new Snapshot(at, focused is null ? 0 : handle, state, signals)));
    }

    /// <summary>Stops every open span (shutdown) at <paramref name="at"/>.</summary>
    public async Task StopAsync(DateTimeOffset at)
    {
        await Tracking.ApplyAsync(_tracker.Stop(at));
        // Close the session-state row as the app does on pause, so the next run does not extend it across the hole.
        await Tracking.ApplyAsync(new SpanDelta { AtUtc = at, State = SessionState.Paused });
        _tracker = new SpanTracker(TimeSpan.FromDays(1));
    }

    /// <summary>Focuses <paramref name="signal"/> from <paramref name="from"/> to <paramref name="to"/> in state Active, then stops.</summary>
    public async Task FocusAsync(NormalizedSignal signal, DateTimeOffset from, DateTimeOffset to)
    {
        await SnapAsync(from, SessionState.Active, signal);
        await SnapAsync(to, SessionState.Active, signal);
        await StopAsync(to);
    }

    public async Task<Signal> SignalAsync(NormalizedSignal n) =>
        (await Tracking.GetAllSignalsAsync()).Single(s => s.Identity == n.Identity);

    public async Task<Assignment?> UnscopedAsync(long signalId) =>
        (await Assignments.GetAllAsync()).SingleOrDefault(a => a.SignalId == signalId && !a.IsScoped);

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort.
        }
    }
}

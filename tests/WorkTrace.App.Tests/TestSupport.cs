using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using WorkTrace.App.Reports;
using WorkTrace.App.Runtime;
using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests;

internal sealed class FakeClock(DateTimeOffset now) : IClock
{
    private readonly Lock _sync = new();
    private DateTimeOffset _now = now;

    public DateTimeOffset UtcNow
    {
        get
        {
            lock (_sync)
            {
                return _now;
            }
        }

        set
        {
            lock (_sync)
            {
                _now = value;
            }
        }
    }

    public void Advance(TimeSpan by) => UtcNow += by;
}

/// <summary>A temporary directory under %TEMP%\worktrace-app-tests, removed on dispose (best effort).</summary>
internal sealed class TempDirectory : IDisposable
{
    private static readonly string Root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "worktrace-app-tests");

    public TempDirectory()
    {
        CleanStale();
        Path = System.IO.Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort; stale directories are removed by a later run.
        }
    }

    private static void CleanStale()
    {
        if (!Directory.Exists(Root))
        {
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(Root))
        {
            try
            {
                if (Directory.GetLastWriteTimeUtc(directory) < DateTime.UtcNow.AddHours(-6))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use.
            }
        }
    }
}

/// <summary>
/// A complete app over synthetic data on a temporary SQLite database (the real stores and engines), without hosting.
/// </summary>
internal sealed class TestApp : IDisposable
{
    /// <summary>Fixed zone so day boundaries do not depend on the machine.</summary>
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("test+1", TimeSpan.FromHours(1), "test+1", "test+1");

    private readonly TempDirectory _directory = new();
    private readonly List<Assignment> _assignments = [];

    public TestApp(DateTimeOffset now, Action<IServiceCollection>? configure = null)
    {
        Clock = new FakeClock(now);
        Paths = new DataPaths(_directory.Path);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IClock>(Clock);
        services.AddSingleton(new AppMode(true, true));
        services.AddWorkTraceStorage(Paths.DatabasePath);
        services.AddWorkTraceEngines(Paths.ModelDirectory);
        services.AddSingleton<IAutostart, Demo.NoOpAutostart>();
        services.AddSingleton(sp => new AppControlService(
            sp.GetRequiredService<ITopicStore>(), sp.GetRequiredService<IManualEntryStore>(), sp.GetRequiredService<IPinStore>(),
            sp.GetRequiredService<ISettingsStore>(), Clock, sp.GetRequiredService<AppMode>(), startTimer: false));
        services.AddSingleton<IAppControl>(sp => sp.GetRequiredService<AppControlService>());
        services.AddSingleton<IClassificationRefresher, ClassificationRefresher>();
        services.AddSingleton<LearningJob>();
        services.AddSingleton<RetentionJob>();
        services.AddSingleton(sp => new ReportService(
            sp.GetRequiredService<ITrackingStore>(), sp.GetRequiredService<ITopicStore>(), sp.GetRequiredService<IAssignmentStore>(),
            sp.GetRequiredService<IPinStore>(), sp.GetRequiredService<IManualEntryStore>(), sp.GetRequiredService<ISettingsStore>(),
            sp.GetRequiredService<IAllocationEngine>(), sp.GetRequiredService<IAllocationSummarizer>(), Clock, Zone));
        configure?.Invoke(services);
        Services = services.BuildServiceProvider();

        Services.GetRequiredService<IStorageInitializer>().InitializeAsync().GetAwaiter().GetResult();
        Tracking = Services.GetRequiredService<ITrackingStore>();
        Topics = Services.GetRequiredService<ITopicStore>();
        Rules = Services.GetRequiredService<IRuleStore>();
        Labels = Services.GetRequiredService<ILabelStore>();
        Assignments = Services.GetRequiredService<IAssignmentStore>();
        Suggestions = Services.GetRequiredService<ISuggestionStore>();
        Pins = Services.GetRequiredService<IPinStore>();
        Manual = Services.GetRequiredService<IManualEntryStore>();
        Settings = Services.GetRequiredService<ISettingsStore>();
        Control = Services.GetRequiredService<AppControlService>();
        Reports = Services.GetRequiredService<ReportService>();
    }

    public FakeClock Clock { get; }
    public DataPaths Paths { get; }
    public ServiceProvider Services { get; }
    public ITrackingStore Tracking { get; }
    public ITopicStore Topics { get; }
    public IRuleStore Rules { get; }
    public ILabelStore Labels { get; }
    public IAssignmentStore Assignments { get; }
    public ISuggestionStore Suggestions { get; }
    public IPinStore Pins { get; }
    public IManualEntryStore Manual { get; }
    public ISettingsStore Settings { get; }
    public AppControlService Control { get; }
    public ReportService Reports { get; }

    public Task<Topic> TopicAsync(string name, long? parent = null, bool billable = true) =>
        Topics.CreateAsync(new Topic { Name = name, ParentId = parent, Billable = billable });

    /// <summary>Inserts a stored signal directly (test setup only; the app goes through the tracking store).</summary>
    public long Signal(SignalSource source, string key, PrivacyClass privacy = PrivacyClass.Business)
    {
        var placeholder = key is SignalKey.PrivateKey or SignalKey.ExpiredKey;
        return Insert(
            "INSERT INTO signal (source, process, key, display_name, privacy, attributes, first_seen_utc, last_seen_utc) " +
            "VALUES ($source, $process, $key, $display, $privacy, '{}', $first, $last) RETURNING id",
            ("$source", (long)source), ("$process", placeholder ? "" : "test"), ("$key", key), ("$display", key),
            ("$privacy", (long)privacy), ("$first", Ms(Clock.UtcNow.AddDays(-30))), ("$last", Ms(Clock.UtcNow)));
    }

    /// <summary>Adds an unscoped assignment (replacing the stored set with everything assigned so far).</summary>
    public void Assign(long signal, Disposition disposition, long? topic = null)
    {
        _assignments.Add(new Assignment { SignalId = signal, Disposition = disposition, TopicId = topic });
        Assignments.ReplaceAllAsync([.. _assignments]).GetAwaiter().GetResult();
    }

    /// <summary>A closed focused span and a closed present span.</summary>
    public void Focus(long signal, DateTimeOffset start, DateTimeOffset end)
    {
        foreach (var kind in new[] { SpanKind.Focused, SpanKind.Present })
        {
            Insert("INSERT INTO span (signal_id, kind, start_utc, end_utc, is_open) VALUES ($signal, $kind, $start, $end, 0) RETURNING id",
                ("$signal", signal), ("$kind", (long)kind), ("$start", Ms(start)), ("$end", Ms(end)));
        }
    }

    public void State(SessionState state, DateTimeOffset start, DateTimeOffset end) =>
        Insert("INSERT INTO session_state (state, start_utc, end_utc, is_open) VALUES ($state, $start, $end, 0) RETURNING id",
            ("$state", (long)state), ("$start", Ms(start)), ("$end", Ms(end)));

    public void Dispose()
    {
        Services.Dispose();
        _directory.Dispose();
    }

    private static long Ms(DateTimeOffset at) => at.ToUnixTimeMilliseconds();

    private long Insert(string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = new SqliteConnection($"Data Source={Paths.DatabasePath};Pooling=False");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}

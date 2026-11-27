using System.Collections.Frozen;
using Microsoft.Data.Sqlite;
using WorkTrace.Core.Model;

namespace WorkTrace.Data.Tests;

/// <summary>A fresh temp-file database per test class instance (xUnit creates one per test); deleted afterwards.</summary>
public abstract class DbTestBase : IAsyncLifetime
{
    protected static readonly DateTimeOffset T0 = new(2026, 3, 2, 8, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "worktrace-data-tests", Guid.NewGuid().ToString("N"));

    protected DbTestBase()
    {
        Db = new SqliteDatabase(Path.Combine(_directory, "test.db"));
        Initializer = new StorageInitializer(Db);
        Tracking = new TrackingStore(Db);
        Topics = new TopicStore(Db, TimeProvider.System);
        Rules = new RuleStore(Db, TimeProvider.System);
        Labels = new LabelStore(Db, TimeProvider.System);
        Assignments = new AssignmentStore(Db);
        Suggestions = new SuggestionStore(Db, TimeProvider.System);
        Pins = new PinStore(Db);
        Manual = new ManualEntryStore(Db);
        Settings = new SettingsStore(Db);
    }

    internal SqliteDatabase Db { get; }
    internal StorageInitializer Initializer { get; }
    internal TrackingStore Tracking { get; }
    internal TopicStore Topics { get; }
    internal RuleStore Rules { get; }
    internal LabelStore Labels { get; }
    internal AssignmentStore Assignments { get; }
    internal SuggestionStore Suggestions { get; }
    internal PinStore Pins { get; }
    internal ManualEntryStore Manual { get; }
    internal SettingsStore Settings { get; }

    public Task InitializeAsync() => Initializer.InitializeAsync();

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort; the OS temp cleanup removes leftovers.
        }

        return Task.CompletedTask;
    }

    protected static DateTimeOffset T(double seconds) => T0.AddSeconds(seconds);

    protected static NormalizedSignal Sig(
        string key,
        PrivacyClass privacy = PrivacyClass.Business,
        SignalSource source = SignalSource.Window,
        string process = "acmeapp",
        string? display = null,
        params (string Key, string Value)[] attributes) => new()
    {
        Identity = new SignalKey(source, process, key),
        DisplayName = display ?? key,
        Privacy = privacy,
        Attributes = attributes.ToFrozenDictionary(a => a.Key, a => a.Value),
    };

    protected static SpanStart Start(NormalizedSignal signal, SpanKind kind, DateTimeOffset at) => new(signal, kind, at);

    protected static SpanStop Stop(NormalizedSignal signal, SpanKind kind, DateTimeOffset at) => new(signal.Identity, kind, at);

    protected Task Apply(
        DateTimeOffset at,
        SessionState state = SessionState.Active,
        IReadOnlyList<SpanStart>? started = null,
        IReadOnlyList<SpanStop>? stopped = null,
        IReadOnlyList<NormalizedSignal>? updates = null,
        bool discontinuity = false) =>
        Tracking.ApplyAsync(new SpanDelta
        {
            AtUtc = at,
            State = state,
            Discontinuity = discontinuity,
            Started = started ?? [],
            Stopped = stopped ?? [],
            AttributeUpdates = updates ?? [],
        });

    protected async Task<Signal> SignalByKey(string key, string process = "acmeapp", SignalSource source = SignalSource.Window) =>
        (await Tracking.GetAllSignalsAsync()).Single(s => s.Identity == new SignalKey(source, process, key));

    protected async Task<IReadOnlyList<Span>> AllSpans() =>
        await Tracking.GetSpansAsync(DateTimeOffset.FromUnixTimeMilliseconds(0), DateTimeOffset.MaxValue.AddDays(-1));

    protected long Scalar(string sql)
    {
        using var c = Db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    protected void Exec(string sql)
    {
        using var c = Db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    protected async Task<Topic> NewTopic(string name, long? parent = null) =>
        await Topics.CreateAsync(new Topic { Name = name, ParentId = parent });
}

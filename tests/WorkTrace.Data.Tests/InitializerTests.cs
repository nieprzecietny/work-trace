using Microsoft.Extensions.DependencyInjection;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Data.Tests;

public sealed class InitializerTests : DbTestBase
{
    [Fact]
    public async Task Migrations_are_idempotent_and_tracked_by_user_version()
    {
        var latest = StorageInitializer.GetMigrations().Max(m => m.Version);
        Assert.Equal(latest, Scalar("PRAGMA user_version"));

        await Topics.CreateAsync(new Topic { Name = "acme" });
        await Initializer.InitializeAsync();
        await Initializer.InitializeAsync();

        Assert.Equal(latest, Scalar("PRAGMA user_version"));
        Assert.Single(await Topics.GetAllAsync());
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'signal'"));
    }

    [Fact]
    public void Connection_uses_wal_foreign_keys_and_busy_timeout()
    {
        Assert.Equal("wal", ScalarText("PRAGMA journal_mode"));
        Assert.Equal(1, Scalar("PRAGMA foreign_keys"));
        Assert.True(Scalar("PRAGMA busy_timeout") > 0);
    }

    [Fact]
    public void Migrations_are_ordered_and_start_with_001()
    {
        var migrations = StorageInitializer.GetMigrations();
        Assert.Equal(1, migrations[0].Version);
        Assert.Equal(migrations.OrderBy(m => m.Version).ToList(), migrations);
    }

    [Fact]
    public async Task Crash_recovery_closes_open_rows_at_last_heartbeat()
    {
        var a = Sig("acme-report");
        await Apply(T(0), started: [Start(a, SpanKind.Present, T(0)), Start(a, SpanKind.Focused, T(0))]);
        await Apply(T(2));
        await Apply(T(4));

        // Simulated crash: no stop. Restart.
        await Initializer.InitializeAsync();

        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM span WHERE is_open = 1"));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM session_state WHERE is_open = 1"));
        var spans = await AllSpans();
        Assert.Equal(2, spans.Count);
        Assert.All(spans, s => Assert.Equal(T(4), s.EndUtc));
        var states = await Tracking.GetSessionStatesAsync(T(-10), T(10));
        Assert.Equal(T(4), Assert.Single(states).EndUtc);

        // After restart a new start opens a new span instead of reviving the old one.
        await Apply(T(100), started: [Start(a, SpanKind.Focused, T(100))]);
        await Apply(T(102));
        var focused = (await AllSpans()).Where(s => s.Kind == SpanKind.Focused).OrderBy(s => s.StartUtc).ToList();
        Assert.Equal(2, focused.Count);
        Assert.Equal(T(4), focused[0].EndUtc);
        Assert.Equal(T(100), focused[1].StartUtc);
        Assert.Equal(T(102), focused[1].EndUtc);
    }

    [Fact]
    public async Task AddWorkTraceData_registers_every_store_as_singleton()
    {
        var path = Path.Combine(Path.GetTempPath(), "worktrace-data-tests", Guid.NewGuid().ToString("N"), "di.db");
        var services = new ServiceCollection().AddWorkTraceData(path);
        await using (var provider = services.BuildServiceProvider())
        {
            Type[] types =
            [
                typeof(IStorageInitializer), typeof(ITrackingStore), typeof(ITopicStore), typeof(IRuleStore), typeof(ILabelStore),
                typeof(IAssignmentStore), typeof(ISuggestionStore), typeof(IPinStore), typeof(IManualEntryStore), typeof(ISettingsStore),
            ];
            foreach (var type in types)
            {
                Assert.Same(provider.GetRequiredService(type), provider.GetRequiredService(type));
                Assert.Single(services, d => d.ServiceType == type && d.Lifetime == ServiceLifetime.Singleton);
            }

            await provider.GetRequiredService<IStorageInitializer>().InitializeAsync();
            var settings = await provider.GetRequiredService<ISettingsStore>().GetAsync();
            Assert.Equal(new TrackerSettings().DecayMinutes, settings.DecayMinutes);
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
    }

    private string ScalarText(string sql)
    {
        using var c = Db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return (string)cmd.ExecuteScalar()!;
    }
}

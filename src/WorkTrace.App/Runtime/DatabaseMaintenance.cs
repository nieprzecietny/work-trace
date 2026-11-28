using Microsoft.Data.Sqlite;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using WorkTrace.Core.Privacy;

namespace WorkTrace.App.Runtime;

/// <summary>
/// Housekeeping the store interfaces do not cover, on the same database file: the "builtin rules seeded" marker in
/// the generic <c>setting</c> key/value table, and secure compaction after a privacy purge.
/// </summary>
/// <remarks>
/// SQLite keeps deleted row content in free pages of the database file and in old frames of the WAL until they are
/// reused. A scrub or a retention collapse therefore does not remove the text from disk by itself.
/// <see cref="CompactAsync"/> rewrites the database (VACUUM) and truncates the WAL so the purged content is gone
/// from both files.
/// </remarks>
public sealed class DatabaseMaintenance(string databasePath)
{
    internal const string BuiltinSeededKey = "builtin_rules_seeded";

    private readonly SemaphoreSlim _gate = new(1, 1);

    public string DatabasePath { get; } = Path.GetFullPath(databasePath);

    /// <summary>
    /// Seeds <see cref="BuiltinRules.All"/> in list order exactly once per database. A marker row records the
    /// seeding, so rules the user later deletes or disables never come back. A run interrupted between the rules and
    /// the marker resumes without duplicating the rules already created.
    /// </summary>
    /// <returns>The number of rules created.</returns>
    public async Task<int> SeedBuiltinRulesAsync(IRuleStore rules, CancellationToken ct = default)
    {
        if (ReadSetting(BuiltinSeededKey) is not null)
        {
            return 0;
        }

        var existing = (await rules.GetAllAsync(ct))
            .Where(r => r.Origin == RuleOrigin.Builtin)
            .Select(KeyOf)
            .ToHashSet();
        var created = 0;
        foreach (var rule in BuiltinRules.All)
        {
            if (existing.Add(KeyOf(rule)))
            {
                await rules.CreateAsync(rule, ct);
                created++;
            }
        }

        WriteSetting(BuiltinSeededKey, "1");
        return created;
    }

    /// <summary>Rewrites the database and empties the WAL so content of deleted rows does not survive on disk.</summary>
    public async Task CompactAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                using var connection = Open();
                Execute(connection, "PRAGMA wal_checkpoint(TRUNCATE);");
                Execute(connection, "VACUUM;");
                Execute(connection, "PRAGMA wal_checkpoint(TRUNCATE);");
            }, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    internal string? ReadSetting(string key)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM setting WHERE key = $key";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }

    internal void WriteSetting(string key, string value)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO setting (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value";
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWrite,
            // No pooling: nothing keeps the file open afterwards (the demo deletes its directory on exit).
            Pooling = false,
            DefaultTimeout = 30,
        }.ToString());
        connection.Open();
        Execute(connection, "PRAGMA busy_timeout = 30000;");
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static (RuleAction, RuleField, MatchType, SignalSource?, string) KeyOf(Rule rule) =>
        (rule.Action, rule.Field, rule.Match, rule.Source, rule.Pattern.ToLowerInvariant());
}

/// <summary>
/// <see cref="ITrackingStore"/> decorator: after a scrub or a retention collapse the database is compacted so the
/// purged content is gone from the files, not only from the tables (design section 2.4).
/// </summary>
public sealed class CompactingTrackingStore(ITrackingStore inner, DatabaseMaintenance maintenance) : ITrackingStore
{
    public Task ApplyAsync(SpanDelta delta, CancellationToken ct = default) => inner.ApplyAsync(delta, ct);

    public Task<IReadOnlyList<Span>> GetSpansAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
        inner.GetSpansAsync(fromUtc, toUtc, ct);

    public Task<IReadOnlyList<SessionStateSpan>> GetSessionStatesAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
        inner.GetSessionStatesAsync(fromUtc, toUtc, ct);

    public Task<IReadOnlyList<Signal>> GetAllSignalsAsync(CancellationToken ct = default) => inner.GetAllSignalsAsync(ct);

    public Task<IReadOnlyList<Signal>> GetSignalsAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default) =>
        inner.GetSignalsAsync(ids, ct);

    public Task<Signal?> FindSignalAsync(long id, CancellationToken ct = default) => inner.FindSignalAsync(id, ct);

    public Task<IReadOnlyList<SignalUsage>> GetUsageAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
        inner.GetUsageAsync(fromUtc, toUtc, ct);

    public Task SetPrivacyAsync(long signalId, PrivacyClass privacy, CancellationToken ct = default) =>
        inner.SetPrivacyAsync(signalId, privacy, ct);

    public async Task ScrubSignalAsync(long signalId, CancellationToken ct = default)
    {
        await inner.ScrubSignalAsync(signalId, ct);
        await maintenance.CompactAsync(ct);
    }

    public async Task<int> ExpireUnknownAsync(DateTimeOffset olderThanUtc, CancellationToken ct = default)
    {
        var count = await inner.ExpireUnknownAsync(olderThanUtc, ct);
        if (count > 0)
        {
            await maintenance.CompactAsync(ct);
        }

        return count;
    }
}

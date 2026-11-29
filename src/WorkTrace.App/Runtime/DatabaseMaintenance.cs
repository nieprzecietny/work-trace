using Microsoft.Data.Sqlite;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using WorkTrace.Core.Privacy;

namespace WorkTrace.App.Runtime;

/// <summary>
/// Housekeeping the store interfaces do not cover, on the same database file: the "builtin rules seeded" marker in
/// the generic <c>setting</c> key/value table.
/// </summary>
public sealed class DatabaseMaintenance(string databasePath)
{
    internal const string BuiltinSeededKey = "builtin_rules_seeded";

    public string DatabasePath { get; } = Path.GetFullPath(databasePath);

    /// <summary>
    /// Seeds the builtin rules in list order. A marker row records the version of the list the database was
    /// seeded with: a new database gets <see cref="BuiltinRules.All"/>, an existing one only the entries added
    /// since (<see cref="BuiltinRules.AddedAfter"/>), so rules the user deleted or disabled never come back.
    /// A builtin rule is skipped when any rule already targets the same field and pattern: the user's own choice
    /// for that domain or process stands, and an interrupted run resumes without duplicates.
    /// </summary>
    /// <returns>The number of rules created.</returns>
    public async Task<int> SeedBuiltinRulesAsync(IRuleStore rules, CancellationToken ct = default)
    {
        var seededVersion = SeededVersion();
        if (seededVersion >= BuiltinRules.Version)
        {
            return 0;
        }

        var candidates = seededVersion == 0 ? BuiltinRules.All : BuiltinRules.AddedAfter(seededVersion);
        var taken = (await rules.GetAllAsync(ct)).Select(TargetOf).ToHashSet();
        var created = 0;
        foreach (var rule in candidates)
        {
            if (taken.Add(TargetOf(rule)))
            {
                await rules.CreateAsync(rule, ct);
                created++;
            }
        }

        WriteSetting(BuiltinSeededKey, BuiltinRules.Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return created;
    }

    /// <summary>Version of the builtin list this database was seeded with; 0 when it never was.</summary>
    internal int SeededVersion() =>
        int.TryParse(ReadSetting(BuiltinSeededKey), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version)
            ? version
            : 0;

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

    /// <summary>What a rule is about, whatever it does with it: the field and the pattern.</summary>
    private static (RuleField, string) TargetOf(Rule rule) => (rule.Field, rule.Pattern.Trim().ToLowerInvariant());
}

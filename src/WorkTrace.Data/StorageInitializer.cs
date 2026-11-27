using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;
using WorkTrace.Core.Abstractions;

namespace WorkTrace.Data;

/// <summary>Applies embedded Schema/NNN_*.sql migrations (tracked by PRAGMA user_version) and recovers from a crash.</summary>
internal sealed class StorageInitializer(SqliteDatabase db) : IStorageInitializer
{
    private const string ResourcePrefix = "WorkTrace.Data.Schema.";

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await db.WithWriteLockAsync(connection =>
        {
            Execute(connection, null, "PRAGMA journal_mode = WAL;");
            ApplyMigrations(connection);
        }, ct).ConfigureAwait(false);

        await db.WriteAsync((c, tx) =>
        {
            // Rows left open by an unclean shutdown keep their last heartbeat as the end.
            Execute(c, tx, "UPDATE span SET is_open = 0 WHERE is_open = 1;");
            Execute(c, tx, "UPDATE session_state SET is_open = 0 WHERE is_open = 1;");
        }, ct).ConfigureAwait(false);
    }

    internal static IReadOnlyList<(int Version, string Name)> GetMigrations()
    {
        var list = new List<(int, string)>();
        foreach (var name in typeof(StorageInitializer).Assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal) || !name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var file = name[ResourcePrefix.Length..];
            var underscore = file.IndexOf('_');
            if (underscore <= 0 || !int.TryParse(file[..underscore], NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            {
                throw new InvalidOperationException($"Migration resource '{file}' does not start with a number.");
            }

            list.Add((version, name));
        }

        list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        for (var i = 1; i < list.Count; i++)
        {
            if (list[i].Item1 == list[i - 1].Item1)
            {
                throw new InvalidOperationException($"Duplicate migration version {list[i].Item1}.");
            }
        }

        return list;
    }

    internal static long GetUserVersion(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return (long)cmd.ExecuteScalar()!;
    }

    private static void ApplyMigrations(SqliteConnection connection)
    {
        var current = GetUserVersion(connection);
        foreach (var (version, resource) in GetMigrations())
        {
            if (version <= current)
            {
                continue;
            }

            var sql = ReadResource(resource);
            using var tx = connection.BeginTransaction(deferred: false);
            Execute(connection, tx, sql);
            Execute(connection, tx, $"PRAGMA user_version = {version.ToString(CultureInfo.InvariantCulture)};");
            tx.Commit();
            current = version;
        }
    }

    private static string ReadResource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing migration resource {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? tx, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}

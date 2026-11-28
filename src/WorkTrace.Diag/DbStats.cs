using System.Globalization;
using Microsoft.Data.Sqlite;
using WorkTrace.Core.Model;

namespace WorkTrace.Diag;

/// <summary>
/// Counts only. PRIVACY: never select or print a content column; table names come from the schema, enum values
/// are printed by name.
/// </summary>
internal static class DbStats
{
    public static int Print(string databasePath)
    {
        if (!File.Exists(databasePath))
        {
            Console.WriteLine("database not found");
            return 4;
        }

        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
            connection.Open();

            var tables = new List<string>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    tables.Add(reader.GetString(0));
                }
            }

            Console.WriteLine("rows per table:");
            foreach (var table in tables)
            {
                Console.WriteLine($"    {table}: {Scalar(connection, $"SELECT COUNT(*) FROM \"{table.Replace("\"", "\"\"", StringComparison.Ordinal)}\"")}");
            }

            if (tables.Contains("signal"))
            {
                Console.WriteLine("signals per source:");
                foreach (var (value, count) in Groups(connection, "source"))
                {
                    Console.WriteLine($"    {Name<SignalSource>(value)}: {count}");
                }

                Console.WriteLine("signals per privacy class:");
                foreach (var (value, count) in Groups(connection, "privacy"))
                {
                    Console.WriteLine($"    {Name<PrivacyClass>(value)}: {count}");
                }
            }

            return 0;
        }
        catch (SqliteException ex)
        {
            Console.WriteLine($"database could not be read: {ex.GetType().Name} {ex.SqliteErrorCode.ToString(CultureInfo.InvariantCulture)}");
            return 4;
        }
    }

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static List<(long Value, long Count)> Groups(SqliteConnection connection, string column)
    {
        var result = new List<(long, long)>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {column}, COUNT(*) FROM signal GROUP BY {column} ORDER BY {column}";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add((reader.GetInt64(0), reader.GetInt64(1)));
        }

        return result;
    }

    private static string Name<TEnum>(long value)
        where TEnum : struct, Enum =>
        Enum.IsDefined(typeof(TEnum), (int)value) ? ((TEnum)(object)(int)value).ToString() : value.ToString(CultureInfo.InvariantCulture);
}

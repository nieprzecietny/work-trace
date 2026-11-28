using System.Reflection;
using Microsoft.Data.Sqlite;

namespace WorkTrace.App.Workbench;

/// <summary>
/// Removes the remnants of deleted rows from the storage files after a privacy scrub.
/// </summary>
/// <remarks>
/// Workaround: <c>ITrackingStore.ScrubSignalAsync</c> deletes the signal row, but SQLite leaves the deleted cell
/// bytes in free space of the database file and older page versions in the WAL (no <c>secure_delete</c>, no
/// checkpoint). Until the storage package does this itself, the triage page calls <see cref="CompactAsync"/>
/// after every scrub. Belongs in WorkTrace.Data; see the H2 report.
/// </remarks>
public interface IStorageCompactor
{
    /// <summary>Best effort; never throws for a busy or missing database.</summary>
    Task CompactAsync(CancellationToken ct = default);
}

/// <summary>No storage file (demo / in-memory stores): nothing to do.</summary>
public sealed class NoOpStorageCompactor : IStorageCompactor
{
    public Task CompactAsync(CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>VACUUM plus a truncating WAL checkpoint on the SQLite file of the registered stores.</summary>
public sealed class SqliteStorageCompactor(string databasePath) : IStorageCompactor
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string DatabasePath { get; } = databasePath;

    public async Task CompactAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                var builder = new SqliteConnectionStringBuilder
                {
                    DataSource = DatabasePath,
                    Mode = SqliteOpenMode.ReadWrite,
                    Pooling = false,
                    DefaultTimeout = 10,
                };
                using var connection = new SqliteConnection(builder.ToString());
                connection.Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "PRAGMA busy_timeout = 10000; PRAGMA secure_delete = ON; VACUUM; PRAGMA wal_checkpoint(TRUNCATE);";
                cmd.ExecuteNonQuery();
            }, ct);
        }
        catch (SqliteException)
        {
            // Busy or locked: the next scrub tries again. Never surface storage internals to the page.
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Finds the database file of the WorkTrace.Data stores among the registrations (the internal
    /// <c>WorkTrace.Data.SqliteDatabase</c> singleton and its <c>DatabasePath</c>); null when the stores are not SQLite.
    /// </summary>
    internal static string? FindDatabasePath(IServiceCollection services, IServiceProvider provider)
    {
        var descriptor = services.FirstOrDefault(d => d.ServiceType.FullName == "WorkTrace.Data.SqliteDatabase");
        if (descriptor is null)
        {
            return null;
        }

        var instance = descriptor.ImplementationInstance ?? provider.GetService(descriptor.ServiceType);
        return instance?.GetType().GetProperty("DatabasePath", BindingFlags.Public | BindingFlags.Instance)?.GetValue(instance) as string;
    }
}

using Microsoft.Data.Sqlite;

namespace WorkTrace.Data;

/// <summary>
/// Connection factory for one database file. Reads open their own pooled connection (WAL lets them run beside
/// the writer); writes are serialized through one in-process lock and run in an IMMEDIATE transaction.
/// </summary>
/// <remarks>
/// Deleted content must not survive on disk (privacy purge, retention). Every connection therefore runs with
/// <c>secure_delete</c>, which overwrites freed cells and pages with zeros, and after a purge the WAL is written
/// back and truncated (<see cref="PurgeDeletedContentAsync"/>), because older WAL frames and the not yet
/// checkpointed pages of the main file still hold the old bytes.
/// </remarks>
internal sealed class SqliteDatabase
{
    private const int BusyTimeoutMs = 5000;

    private const int PurgeAttempts = 5;

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private volatile bool _purgePending;

    public SqliteDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        DatabasePath = fullPath;
        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
            ForeignKeys = true,
            DefaultTimeout = BusyTimeoutMs / 1000,
        }.ToString();
    }

    public string DatabasePath { get; }

    public string ConnectionString { get; }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(ConnectionString);
        try
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"PRAGMA busy_timeout = {BusyTimeoutMs}; PRAGMA synchronous = NORMAL; PRAGMA secure_delete = ON;";
            cmd.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public Task<T> ReadAsync<T>(Func<SqliteConnection, T> read, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(ct);
        }

        try
        {
            using var connection = Open();
            return Task.FromResult(read(connection));
        }
        catch (Exception ex)
        {
            return Task.FromException<T>(ex);
        }
    }

    public async Task<T> WriteAsync<T>(Func<SqliteConnection, SqliteTransaction, T> write, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            using var connection = Open();
            using var tx = connection.BeginTransaction(deferred: false);
            var result = write(connection, tx);
            tx.Commit();
            if (_purgePending)
            {
                // An earlier purge could not empty the WAL (a reader was active): try again now.
                TryTruncateWal(connection);
            }

            return result;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task WriteAsync(Action<SqliteConnection, SqliteTransaction> write, CancellationToken ct) =>
        WriteAsync((c, tx) =>
        {
            write(c, tx);
            return 0;
        }, ct);

    /// <summary>
    /// Call after deleting content that must not remain on disk: writes the WAL back into the database file and
    /// truncates it. When a reader keeps the WAL busy the purge stays pending and is retried after later writes.
    /// </summary>
    public async Task PurgeDeletedContentAsync(CancellationToken ct)
    {
        _purgePending = true;
        for (var attempt = 0; attempt < PurgeAttempts && _purgePending; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
            }

            await WithWriteLockAsync(TryTruncateWal, ct).ConfigureAwait(false);
        }
    }

    private void TryTruncateWal(SqliteConnection connection)
    {
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            using var reader = cmd.ExecuteReader();
            // Columns: busy, frames in the WAL, frames checkpointed. busy = 0 means everything was written back.
            if (reader.Read() && reader.GetInt64(0) == 0)
            {
                _purgePending = false;
            }
        }
        catch (SqliteException)
        {
            // Still pending; the next write retries.
        }
    }

    /// <summary>Runs work under the write lock on a connection without an enclosing transaction (migrations, pragmas).</summary>
    public async Task WithWriteLockAsync(Action<SqliteConnection> work, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            using var connection = Open();
            work(connection);
        }
        finally
        {
            _writeLock.Release();
        }
    }
}

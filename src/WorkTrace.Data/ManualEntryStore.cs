using Dapper;
using Microsoft.Data.Sqlite;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Data;

internal sealed class ManualEntryStore(SqliteDatabase db) : IManualEntryStore
{
    private const string Columns =
        "id AS Id, topic_id AS TopicId, start_utc AS StartUtc, end_utc AS EndUtc, activity AS Activity, note AS Note, origin AS Origin";

    public Task<IReadOnlyList<ManualEntry>> GetAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
        db.ReadAsync<IReadOnlyList<ManualEntry>>(c => c.Query<Row>(
                $"SELECT {Columns} FROM manual_entry WHERE start_utc < @to AND (end_utc IS NULL OR end_utc > @from) ORDER BY start_utc, id",
                new { from = DbConvert.ToMs(fromUtc), to = DbConvert.ToMs(toUtc) })
            .Select(r => r.ToModel()).ToList(), ct);

    public Task<ManualEntry?> GetRunningAsync(CancellationToken ct = default) =>
        db.ReadAsync(c => c.QueryFirstOrDefault<Row>(
            $"SELECT {Columns} FROM manual_entry WHERE end_utc IS NULL ORDER BY start_utc DESC, id DESC LIMIT 1")?.ToModel(), ct);

    public Task<ManualEntry> CreateAsync(ManualEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return db.WriteAsync((c, tx) =>
        {
            if (entry.IsRunning)
            {
                EnsureNoOtherRunning(c, tx, exceptId: null);
            }

            var id = c.ExecuteScalar<long>(
                "INSERT INTO manual_entry (topic_id, start_utc, end_utc, activity, note, origin) " +
                "VALUES (@TopicId, @StartUtc, @EndUtc, @Activity, @Note, @Origin) RETURNING id",
                Params(entry), tx);
            return entry with { Id = id };
        }, ct);
    }

    public Task UpdateAsync(ManualEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return db.WriteAsync((c, tx) =>
        {
            if (entry.IsRunning)
            {
                EnsureNoOtherRunning(c, tx, exceptId: entry.Id);
            }

            c.Execute(
                "UPDATE manual_entry SET topic_id = @TopicId, start_utc = @StartUtc, end_utc = @EndUtc, activity = @Activity, " +
                "note = @Note, origin = @Origin WHERE id = @Id",
                Params(entry), tx);
        }, ct);
    }

    public Task DeleteAsync(long id, CancellationToken ct = default) =>
        db.WriteAsync((c, tx) => c.Execute("DELETE FROM manual_entry WHERE id = @id", new { id }, tx), ct);

    private static void EnsureNoOtherRunning(SqliteConnection c, SqliteTransaction tx, long? exceptId)
    {
        var running = c.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM manual_entry WHERE end_utc IS NULL AND (@exceptId IS NULL OR id <> @exceptId)",
            new { exceptId }, tx);
        if (running > 0)
        {
            throw new InvalidOperationException("Another manual entry is already running.");
        }
    }

    private static object Params(ManualEntry e) => new
    {
        e.Id,
        e.TopicId,
        StartUtc = DbConvert.ToMs(e.StartUtc),
        EndUtc = DbConvert.ToMs(e.EndUtc),
        e.Activity,
        e.Note,
        Origin = (long)e.Origin,
    };

    private sealed class Row
    {
        public long Id { get; set; }
        public long? TopicId { get; set; }
        public long StartUtc { get; set; }
        public long? EndUtc { get; set; }
        public string? Activity { get; set; }
        public string? Note { get; set; }
        public long Origin { get; set; }

        public ManualEntry ToModel() => new()
        {
            Id = Id,
            TopicId = TopicId,
            StartUtc = DbConvert.FromMs(StartUtc),
            EndUtc = DbConvert.FromMs(EndUtc),
            Activity = Activity,
            Note = Note,
            Origin = (ManualEntryOrigin)Origin,
        };
    }
}

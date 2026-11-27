using Dapper;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Data;

internal sealed class LabelStore(SqliteDatabase db, TimeProvider time) : ILabelStore
{
    private const string Columns =
        "id AS Id, signal_id AS SignalId, topic_id AS TopicId, note AS Note, from_utc AS FromUtc, to_utc AS ToUtc, created_utc AS CreatedUtc";

    public Task<IReadOnlyList<Label>> GetAllAsync(CancellationToken ct = default) =>
        db.ReadAsync<IReadOnlyList<Label>>(c => c.Query<Row>($"SELECT {Columns} FROM label ORDER BY id").Select(r => r.ToModel()).ToList(), ct);

    public Task<IReadOnlyList<Label>> GetForSignalAsync(long signalId, CancellationToken ct = default) =>
        db.ReadAsync<IReadOnlyList<Label>>(c => c.Query<Row>($"SELECT {Columns} FROM label WHERE signal_id = @signalId ORDER BY id", new { signalId })
            .Select(r => r.ToModel()).ToList(), ct);

    public Task<Label> CreateAsync(Label label, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(label);
        var created = label.CreatedUtc == default ? time.GetUtcNow() : label.CreatedUtc;
        return db.WriteAsync((c, tx) =>
        {
            if (!label.IsScoped)
            {
                c.Execute("DELETE FROM label WHERE signal_id = @SignalId AND from_utc IS NULL AND to_utc IS NULL", new { label.SignalId }, tx);
            }

            var id = c.ExecuteScalar<long>(
                "INSERT INTO label (signal_id, topic_id, note, from_utc, to_utc, created_utc) " +
                "VALUES (@SignalId, @TopicId, @Note, @FromUtc, @ToUtc, @CreatedUtc) RETURNING id",
                new
                {
                    label.SignalId,
                    label.TopicId,
                    label.Note,
                    FromUtc = DbConvert.ToMs(label.FromUtc),
                    ToUtc = DbConvert.ToMs(label.ToUtc),
                    CreatedUtc = DbConvert.ToMs(created),
                }, tx);
            return label with { Id = id, CreatedUtc = DbConvert.FromMs(DbConvert.ToMs(created)) };
        }, ct);
    }

    public Task DeleteAsync(long id, CancellationToken ct = default) =>
        db.WriteAsync((c, tx) => c.Execute("DELETE FROM label WHERE id = @id", new { id }, tx), ct);

    private sealed class Row
    {
        public long Id { get; set; }
        public long SignalId { get; set; }
        public long TopicId { get; set; }
        public string? Note { get; set; }
        public long? FromUtc { get; set; }
        public long? ToUtc { get; set; }
        public long CreatedUtc { get; set; }

        public Label ToModel() => new()
        {
            Id = Id,
            SignalId = SignalId,
            TopicId = TopicId,
            Note = Note,
            FromUtc = DbConvert.FromMs(FromUtc),
            ToUtc = DbConvert.FromMs(ToUtc),
            CreatedUtc = DbConvert.FromMs(CreatedUtc),
        };
    }
}

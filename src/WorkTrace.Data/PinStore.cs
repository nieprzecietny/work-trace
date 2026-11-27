using Dapper;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Data;

internal sealed class PinStore(SqliteDatabase db) : IPinStore
{
    private const string Columns = "id AS Id, topic_id AS TopicId, start_utc AS StartUtc, end_utc AS EndUtc, note AS Note";

    public Task<IReadOnlyList<Pin>> GetAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
        db.ReadAsync<IReadOnlyList<Pin>>(c => c.Query<Row>(
                $"SELECT {Columns} FROM pin WHERE start_utc < @to AND (end_utc IS NULL OR end_utc > @from) ORDER BY start_utc, id",
                new { from = DbConvert.ToMs(fromUtc), to = DbConvert.ToMs(toUtc) })
            .Select(r => r.ToModel()).ToList(), ct);

    public Task<IReadOnlyList<Pin>> GetActiveAsync(CancellationToken ct = default) =>
        db.ReadAsync<IReadOnlyList<Pin>>(c => c.Query<Row>($"SELECT {Columns} FROM pin WHERE end_utc IS NULL ORDER BY start_utc, id")
            .Select(r => r.ToModel()).ToList(), ct);

    public Task<Pin> StartAsync(long topicId, string? note, DateTimeOffset atUtc, CancellationToken ct = default) =>
        db.WriteAsync((c, tx) =>
        {
            var existing = c.QueryFirstOrDefault<Row>(
                $"SELECT {Columns} FROM pin WHERE topic_id = @topicId AND end_utc IS NULL ORDER BY id LIMIT 1", new { topicId }, tx);
            if (existing is not null)
            {
                return existing.ToModel();
            }

            var start = DbConvert.ToMs(atUtc);
            var id = c.ExecuteScalar<long>(
                "INSERT INTO pin (topic_id, start_utc, end_utc, note) VALUES (@topicId, @start, NULL, @note) RETURNING id",
                new { topicId, start, note }, tx);
            return new Pin { Id = id, TopicId = topicId, StartUtc = DbConvert.FromMs(start), Note = note };
        }, ct);

    public Task StopAsync(long id, DateTimeOffset atUtc, CancellationToken ct = default) =>
        db.WriteAsync((c, tx) => c.Execute(
            "UPDATE pin SET end_utc = MAX(start_utc, @at) WHERE id = @id AND end_utc IS NULL",
            new { id, at = DbConvert.ToMs(atUtc) }, tx), ct);

    private sealed class Row
    {
        public long Id { get; set; }
        public long TopicId { get; set; }
        public long StartUtc { get; set; }
        public long? EndUtc { get; set; }
        public string? Note { get; set; }

        public Pin ToModel() => new()
        {
            Id = Id,
            TopicId = TopicId,
            StartUtc = DbConvert.FromMs(StartUtc),
            EndUtc = DbConvert.FromMs(EndUtc),
            Note = Note,
        };
    }
}

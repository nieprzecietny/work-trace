using Dapper;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Data;

internal sealed class SuggestionStore(SqliteDatabase db, TimeProvider time) : ISuggestionStore
{
    private const string Columns =
        "id AS Id, kind AS Kind, topic_id AS TopicId, signal_id AS SignalId, payload AS Payload, confidence AS Confidence, " +
        "evidence AS Evidence, status AS Status, dedup_key AS DedupKey, created_utc AS CreatedUtc";

    public Task<IReadOnlyList<Suggestion>> GetAsync(SuggestionStatus status, CancellationToken ct = default) =>
        db.ReadAsync<IReadOnlyList<Suggestion>>(c => c.Query<Row>(
                $"SELECT {Columns} FROM suggestion WHERE status = @status ORDER BY confidence DESC, id", new { status = (long)status })
            .Select(r => r.ToModel()).ToList(), ct);

    public Task<Suggestion?> FindAsync(long id, CancellationToken ct = default) =>
        db.ReadAsync(c => c.QuerySingleOrDefault<Row>($"SELECT {Columns} FROM suggestion WHERE id = @id", new { id })?.ToModel(), ct);

    public Task<bool> AddIfNewAsync(Suggestion suggestion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        ArgumentException.ThrowIfNullOrEmpty(suggestion.DedupKey);
        var created = suggestion.CreatedUtc == default ? time.GetUtcNow() : suggestion.CreatedUtc;
        return db.WriteAsync((c, tx) => c.Execute(
            "INSERT INTO suggestion (kind, topic_id, signal_id, payload, confidence, evidence, status, dedup_key, created_utc) " +
            "SELECT @Kind, @TopicId, @SignalId, @Payload, @Confidence, @Evidence, @Status, @DedupKey, @CreatedUtc " +
            "WHERE (@SignalId IS NULL OR EXISTS (SELECT 1 FROM signal WHERE id = @SignalId)) " +
            "AND (@TopicId IS NULL OR EXISTS (SELECT 1 FROM topic WHERE id = @TopicId)) " +
            "ON CONFLICT (dedup_key) DO NOTHING",
            new
            {
                Kind = (long)suggestion.Kind,
                suggestion.TopicId,
                suggestion.SignalId,
                Payload = string.IsNullOrEmpty(suggestion.PayloadJson) ? "{}" : suggestion.PayloadJson,
                suggestion.Confidence,
                Evidence = suggestion.Evidence ?? "",
                Status = (long)suggestion.Status,
                suggestion.DedupKey,
                CreatedUtc = DbConvert.ToMs(created),
            }, tx) == 1, ct);
    }

    public Task SetStatusAsync(long id, SuggestionStatus status, CancellationToken ct = default) =>
        db.WriteAsync((c, tx) => c.Execute("UPDATE suggestion SET status = @status WHERE id = @id", new { id, status = (long)status }, tx), ct);

    private sealed class Row
    {
        public long Id { get; set; }
        public long Kind { get; set; }
        public long? TopicId { get; set; }
        public long? SignalId { get; set; }
        public string Payload { get; set; } = "{}";
        public double Confidence { get; set; }
        public string Evidence { get; set; } = "";
        public long Status { get; set; }
        public string DedupKey { get; set; } = "";
        public long CreatedUtc { get; set; }

        public Suggestion ToModel() => new()
        {
            Id = Id,
            Kind = (SuggestionKind)Kind,
            TopicId = TopicId,
            SignalId = SignalId,
            PayloadJson = Payload,
            Confidence = Confidence,
            Evidence = Evidence,
            Status = (SuggestionStatus)Status,
            DedupKey = DedupKey,
            CreatedUtc = DbConvert.FromMs(CreatedUtc),
        };
    }
}

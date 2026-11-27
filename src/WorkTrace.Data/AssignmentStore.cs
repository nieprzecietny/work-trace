using Dapper;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Data;

internal sealed class AssignmentStore(SqliteDatabase db) : IAssignmentStore
{
    public Task<IReadOnlyList<Assignment>> GetAllAsync(CancellationToken ct = default) =>
        db.ReadAsync<IReadOnlyList<Assignment>>(c => c.Query<Row>(
                "SELECT signal_id AS SignalId, disposition AS Disposition, topic_id AS TopicId, method AS Method, confidence AS Confidence, " +
                "rule_id AS RuleId, from_utc AS FromUtc, to_utc AS ToUtc FROM assignment ORDER BY id")
            .Select(r => r.ToModel()).ToList(), ct);

    public Task ReplaceAllAsync(IReadOnlyList<Assignment> assignments, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        return db.WriteAsync((c, tx) =>
        {
            c.Execute("DELETE FROM assignment", transaction: tx);

            // The set is computed from a snapshot; skip rows whose signal (scrubbed/expired) or topic vanished meanwhile.
            c.Execute(
                "INSERT INTO assignment (signal_id, disposition, topic_id, method, confidence, rule_id, from_utc, to_utc) " +
                "SELECT @SignalId, @Disposition, @TopicId, @Method, @Confidence, @RuleId, @FromUtc, @ToUtc " +
                "WHERE EXISTS (SELECT 1 FROM signal WHERE id = @SignalId) " +
                "AND (@TopicId IS NULL OR EXISTS (SELECT 1 FROM topic WHERE id = @TopicId))",
                assignments.Select(a => new
                {
                    a.SignalId,
                    Disposition = (long)a.Disposition,
                    a.TopicId,
                    Method = (long)a.Method,
                    a.Confidence,
                    a.RuleId,
                    FromUtc = DbConvert.ToMs(a.FromUtc),
                    ToUtc = DbConvert.ToMs(a.ToUtc),
                }),
                tx);
        }, ct);
    }

    private sealed class Row
    {
        public long SignalId { get; set; }
        public long Disposition { get; set; }
        public long? TopicId { get; set; }
        public long Method { get; set; }
        public double Confidence { get; set; }
        public long? RuleId { get; set; }
        public long? FromUtc { get; set; }
        public long? ToUtc { get; set; }

        public Assignment ToModel() => new()
        {
            SignalId = SignalId,
            Disposition = (Disposition)Disposition,
            TopicId = TopicId,
            Method = (AssignmentMethod)Method,
            Confidence = Confidence,
            RuleId = RuleId,
            FromUtc = DbConvert.FromMs(FromUtc),
            ToUtc = DbConvert.FromMs(ToUtc),
        };
    }
}

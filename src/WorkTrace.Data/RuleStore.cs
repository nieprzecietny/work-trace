using Dapper;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using MatchType = WorkTrace.Core.Model.MatchType;

namespace WorkTrace.Data;

internal sealed class RuleStore(SqliteDatabase db, TimeProvider time) : IRuleStore
{
    private const string Columns =
        "id AS Id, action AS Action, topic_id AS TopicId, source AS Source, field AS Field, match AS Match, pattern AS Pattern, " +
        "priority AS Priority, origin AS Origin, enabled AS Enabled, note AS Note, created_utc AS CreatedUtc";

    public Task<IReadOnlyList<Rule>> GetAllAsync(CancellationToken ct = default) =>
        db.ReadAsync<IReadOnlyList<Rule>>(c => c.Query<Row>($"SELECT {Columns} FROM rule ORDER BY priority, id")
            .Select(r => r.ToModel()).ToList(), ct);

    public Task<Rule> CreateAsync(Rule rule, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var created = rule.CreatedUtc == default ? time.GetUtcNow() : rule.CreatedUtc;
        return db.WriteAsync((c, tx) =>
        {
            var id = c.ExecuteScalar<long>(
                "INSERT INTO rule (action, topic_id, source, field, match, pattern, priority, origin, enabled, note, created_utc) " +
                "VALUES (@Action, @TopicId, @Source, @Field, @Match, @Pattern, @Priority, @Origin, @Enabled, @Note, @CreatedUtc) RETURNING id",
                Params(rule, created), tx);
            return rule with { Id = id, CreatedUtc = DbConvert.FromMs(DbConvert.ToMs(created)) };
        }, ct);
    }

    public Task UpdateAsync(Rule rule, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return db.WriteAsync((c, tx) => c.Execute(
            "UPDATE rule SET action = @Action, topic_id = @TopicId, source = @Source, field = @Field, match = @Match, " +
            "pattern = @Pattern, priority = @Priority, origin = @Origin, enabled = @Enabled, note = @Note WHERE id = @Id",
            Params(rule, rule.CreatedUtc), tx), ct);
    }

    public Task DeleteAsync(long id, CancellationToken ct = default) =>
        db.WriteAsync((c, tx) =>
        {
            // assignment.rule_id has no foreign key; clear the dangling reference.
            c.Execute("UPDATE assignment SET rule_id = NULL WHERE rule_id = @id", new { id }, tx);
            c.Execute("DELETE FROM rule WHERE id = @id", new { id }, tx);
        }, ct);

    private static object Params(Rule r, DateTimeOffset created) => new
    {
        r.Id,
        Action = (long)r.Action,
        r.TopicId,
        Source = r.Source is { } s ? (long?)s : null,
        Field = (long)r.Field,
        Match = (long)r.Match,
        r.Pattern,
        r.Priority,
        Origin = (long)r.Origin,
        Enabled = r.Enabled ? 1L : 0L,
        r.Note,
        CreatedUtc = DbConvert.ToMs(created),
    };

    private sealed class Row
    {
        public long Id { get; set; }
        public long Action { get; set; }
        public long? TopicId { get; set; }
        public long? Source { get; set; }
        public long Field { get; set; }
        public long Match { get; set; }
        public string Pattern { get; set; } = "";
        public long Priority { get; set; }
        public long Origin { get; set; }
        public long Enabled { get; set; }
        public string? Note { get; set; }
        public long CreatedUtc { get; set; }

        public Rule ToModel() => new()
        {
            Id = Id,
            Action = (RuleAction)Action,
            TopicId = TopicId,
            Source = Source is { } s ? (SignalSource)s : null,
            Field = (RuleField)Field,
            Match = (MatchType)Match,
            Pattern = Pattern,
            Priority = (int)Priority,
            Origin = (RuleOrigin)Origin,
            Enabled = Enabled != 0,
            Note = Note,
            CreatedUtc = DbConvert.FromMs(CreatedUtc),
        };
    }
}

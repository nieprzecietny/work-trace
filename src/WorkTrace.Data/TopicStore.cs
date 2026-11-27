using Dapper;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Data;

internal sealed class TopicStore(SqliteDatabase db, TimeProvider time) : ITopicStore
{
    private const string Columns =
        "id AS Id, parent_id AS ParentId, name AS Name, code AS Code, billable AS Billable, decay_minutes AS DecayMinutes, " +
        "color AS Color, archived AS Archived, notes AS Notes, created_utc AS CreatedUtc";

    public Task<IReadOnlyList<Topic>> GetAllAsync(CancellationToken ct = default) =>
        db.ReadAsync<IReadOnlyList<Topic>>(c => c.Query<Row>($"SELECT {Columns} FROM topic ORDER BY id").Select(r => r.ToModel()).ToList(), ct);

    public Task<Topic?> FindAsync(long id, CancellationToken ct = default) =>
        db.ReadAsync(c => c.QuerySingleOrDefault<Row>($"SELECT {Columns} FROM topic WHERE id = @id", new { id })?.ToModel(), ct);

    public Task<Topic> CreateAsync(Topic topic, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(topic);
        var created = topic.CreatedUtc == default ? time.GetUtcNow() : topic.CreatedUtc;
        return db.WriteAsync((c, tx) =>
        {
            var id = c.ExecuteScalar<long>(
                "INSERT INTO topic (parent_id, name, code, billable, decay_minutes, color, archived, notes, created_utc) " +
                "VALUES (@ParentId, @Name, @Code, @Billable, @DecayMinutes, @Color, @Archived, @Notes, @CreatedUtc) RETURNING id",
                Params(topic, created), tx);
            return topic with { Id = id, CreatedUtc = DbConvert.FromMs(DbConvert.ToMs(created)) };
        }, ct);
    }

    public Task UpdateAsync(Topic topic, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(topic);
        return db.WriteAsync((c, tx) =>
        {
            if (topic.ParentId is { } parent && CreatesCycle(c, tx, topic.Id, parent))
            {
                throw new InvalidOperationException("A topic cannot be moved below itself.");
            }

            c.Execute(
                "UPDATE topic SET parent_id = @ParentId, name = @Name, code = @Code, billable = @Billable, " +
                "decay_minutes = @DecayMinutes, color = @Color, archived = @Archived, notes = @Notes WHERE id = @Id",
                Params(topic, topic.CreatedUtc), tx);
        }, ct);
    }

    public Task DeleteAsync(long id, CancellationToken ct = default) =>
        db.WriteAsync((c, tx) =>
        {
            var referenced = c.ExecuteScalar<long>(
                "SELECT EXISTS (SELECT 1 FROM label WHERE topic_id = @id) OR EXISTS (SELECT 1 FROM rule WHERE topic_id = @id) " +
                "OR EXISTS (SELECT 1 FROM pin WHERE topic_id = @id) OR EXISTS (SELECT 1 FROM manual_entry WHERE topic_id = @id) " +
                "OR EXISTS (SELECT 1 FROM suggestion WHERE topic_id = @id) OR EXISTS (SELECT 1 FROM topic WHERE parent_id = @id)",
                new { id }, tx);
            if (referenced != 0)
            {
                throw new InvalidOperationException("The topic is still referenced; archive it instead.");
            }

            // Assignments are derived data (recomputed by the classifier); drop the ones pointing here.
            c.Execute("DELETE FROM assignment WHERE topic_id = @id", new { id }, tx);
            c.Execute("DELETE FROM topic WHERE id = @id", new { id }, tx);
        }, ct);

    private static bool CreatesCycle(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, long id, long parent)
    {
        long? current = parent;
        var guard = 0;
        while (current is { } node && guard++ < 10_000)
        {
            if (node == id)
            {
                return true;
            }

            current = c.QuerySingleOrDefault<long?>("SELECT parent_id FROM topic WHERE id = @node", new { node }, tx);
        }

        return false;
    }

    private static object Params(Topic t, DateTimeOffset created) => new
    {
        t.Id,
        t.ParentId,
        t.Name,
        t.Code,
        Billable = t.Billable ? 1L : 0L,
        t.DecayMinutes,
        t.Color,
        Archived = t.Archived ? 1L : 0L,
        t.Notes,
        CreatedUtc = DbConvert.ToMs(created),
    };

    private sealed class Row
    {
        public long Id { get; set; }
        public long? ParentId { get; set; }
        public string Name { get; set; } = "";
        public string? Code { get; set; }
        public long Billable { get; set; }
        public long? DecayMinutes { get; set; }
        public string? Color { get; set; }
        public long Archived { get; set; }
        public string? Notes { get; set; }
        public long CreatedUtc { get; set; }

        public Topic ToModel() => new()
        {
            Id = Id,
            ParentId = ParentId,
            Name = Name,
            Code = Code,
            Billable = Billable != 0,
            DecayMinutes = DecayMinutes is { } d ? (int)d : null,
            Color = Color,
            Archived = Archived != 0,
            Notes = Notes,
            CreatedUtc = DbConvert.FromMs(CreatedUtc),
        };
    }
}

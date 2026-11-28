using System.Collections.Frozen;
using Dapper;
using Microsoft.Data.Sqlite;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Data;

internal sealed class TrackingStore(SqliteDatabase db) : ITrackingStore
{
    internal const string PrivateDisplayName = "(prywatne)";
    internal const string ExpiredDisplayName = "(wygasłe)";

    private const string SignalColumns =
        "id AS Id, source AS Source, process AS Process, key AS Key, display_name AS DisplayName, privacy AS Privacy, " +
        "attributes AS Attributes, first_seen_utc AS FirstSeenUtc, last_seen_utc AS LastSeenUtc";

    private const long MsPerDay = 86_400_000;

    public Task ApplyAsync(SpanDelta delta, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(delta);
        return db.WriteAsync((c, tx) =>
        {
            using var batch = new ApplyBatch(c, tx, DbConvert.ToMs(delta.AtUtc));
            batch.Run(delta);
        }, ct);
    }

    public Task<IReadOnlyList<Span>> GetSpansAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
        db.ReadAsync<IReadOnlyList<Span>>(c => c.Query<SpanRow>(
                "SELECT id AS Id, signal_id AS SignalId, kind AS Kind, start_utc AS StartUtc, end_utc AS EndUtc " +
                "FROM span WHERE start_utc < @to AND end_utc > @from ORDER BY start_utc, id",
                new { from = DbConvert.ToMs(fromUtc), to = DbConvert.ToMs(toUtc) })
            .Select(r => r.ToModel()).ToList(), ct);

    public Task<IReadOnlyList<SessionStateSpan>> GetSessionStatesAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
        db.ReadAsync<IReadOnlyList<SessionStateSpan>>(c => c.Query<SessionRow>(
                "SELECT id AS Id, state AS State, start_utc AS StartUtc, end_utc AS EndUtc " +
                "FROM session_state WHERE start_utc < @to AND end_utc > @from ORDER BY start_utc, id",
                new { from = DbConvert.ToMs(fromUtc), to = DbConvert.ToMs(toUtc) })
            .Select(r => new SessionStateSpan(r.Id, (SessionState)r.State, DbConvert.FromMs(r.StartUtc), DbConvert.FromMs(r.EndUtc)))
            .ToList(), ct);

    public Task<IReadOnlyList<Signal>> GetAllSignalsAsync(CancellationToken ct = default) =>
        db.ReadAsync<IReadOnlyList<Signal>>(c => c.Query<SignalRow>($"SELECT {SignalColumns} FROM signal ORDER BY id")
            .Select(r => r.ToModel()).ToList(), ct);

    public Task<IReadOnlyList<Signal>> GetSignalsAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return db.ReadAsync<IReadOnlyList<Signal>>(c =>
        {
            var result = new List<Signal>(ids.Count);
            foreach (var chunk in ids.Distinct().Chunk(500))
            {
                result.AddRange(c.Query<SignalRow>($"SELECT {SignalColumns} FROM signal WHERE id IN @ids", new { ids = chunk })
                    .Select(r => r.ToModel()));
            }

            result.Sort((a, b) => a.Id.CompareTo(b.Id));
            return result;
        }, ct);
    }

    public Task<Signal?> FindSignalAsync(long id, CancellationToken ct = default) =>
        db.ReadAsync(c => c.QuerySingleOrDefault<SignalRow>($"SELECT {SignalColumns} FROM signal WHERE id = @id", new { id })?.ToModel(), ct);

    public Task<IReadOnlyList<SignalUsage>> GetUsageAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        var from = DbConvert.ToMs(fromUtc);
        var to = DbConvert.ToMs(toUtc);
        return db.ReadAsync<IReadOnlyList<SignalUsage>>(c =>
        {
            var rows = c.Query<UsageRow>(
                "SELECT sp.signal_id AS SignalId, sp.kind AS Kind, MAX(sp.start_utc, @from) AS StartUtc, " +
                "MIN(sp.end_utc, @to) AS EndUtc, sg.last_seen_utc AS LastSeenUtc " +
                "FROM span sp JOIN signal sg ON sg.id = sp.signal_id " +
                "WHERE sp.start_utc < @to AND sp.end_utc > @from",
                new { from, to });

            var acc = new Dictionary<long, (long Focused, long Present, long LastSeen, HashSet<long> Days)>();
            foreach (var r in rows)
            {
                if (!acc.TryGetValue(r.SignalId, out var a))
                {
                    a = (0, 0, r.LastSeenUtc, []);
                }

                var length = r.EndUtc - r.StartUtc;
                if ((SpanKind)r.Kind == SpanKind.Focused)
                {
                    a.Focused += length;
                    for (var day = FloorDiv(r.StartUtc, MsPerDay); day <= FloorDiv(r.EndUtc - 1, MsPerDay); day++)
                    {
                        a.Days.Add(day);
                    }
                }
                else if ((SpanKind)r.Kind == SpanKind.Present)
                {
                    a.Present += length;
                }

                acc[r.SignalId] = a;
            }

            return acc
                .OrderBy(kv => kv.Key)
                .Select(kv => new SignalUsage(
                    kv.Key,
                    TimeSpan.FromMilliseconds(kv.Value.Focused),
                    TimeSpan.FromMilliseconds(kv.Value.Present),
                    DbConvert.FromMs(kv.Value.LastSeen),
                    kv.Value.Days.Count))
                .ToList();
        }, ct);
    }

    public Task SetPrivacyAsync(long signalId, PrivacyClass privacy, CancellationToken ct = default)
    {
        if (privacy == PrivacyClass.Private)
        {
            throw new ArgumentException("Use ScrubSignalAsync to make a signal private.", nameof(privacy));
        }

        if (!Enum.IsDefined(privacy))
        {
            throw new ArgumentOutOfRangeException(nameof(privacy));
        }

        return db.WriteAsync((c, tx) =>
            c.Execute("UPDATE signal SET privacy = @p WHERE id = @id", new { id = signalId, p = (long)privacy }, tx), ct);
    }

    public async Task ScrubSignalAsync(long signalId, CancellationToken ct = default)
    {
        var scrubbed = await db.WriteAsync((c, tx) =>
        {
            var row = c.QuerySingleOrDefault<SignalRow>($"SELECT {SignalColumns} FROM signal WHERE id = @id", new { id = signalId }, tx);
            if (row is null || IsPlaceholder(row))
            {
                return false;
            }

            var source = (SignalSource)row.Source;
            Collapse(c, tx, row, SignalKey.PrivatePlaceholder(source), PrivacyClass.Private, PrivateDisplayName);
            return true;
        }, ct).ConfigureAwait(false);

        if (scrubbed)
        {
            // The content must be gone from the files, not only from the tables.
            await db.PurgeDeletedContentAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task<int> ExpireUnknownAsync(DateTimeOffset olderThanUtc, CancellationToken ct = default)
    {
        var expired = await ExpireUnknownCoreAsync(olderThanUtc, ct).ConfigureAwait(false);
        if (expired > 0)
        {
            await db.PurgeDeletedContentAsync(ct).ConfigureAwait(false);
        }

        return expired;
    }

    private Task<int> ExpireUnknownCoreAsync(DateTimeOffset olderThanUtc, CancellationToken ct) =>
        db.WriteAsync((c, tx) =>
        {
            var rows = c.Query<SignalRow>(
                $"SELECT {SignalColumns} FROM signal WHERE privacy = @unknown AND last_seen_utc < @t ORDER BY id",
                new { unknown = (long)PrivacyClass.Unknown, t = DbConvert.ToMs(olderThanUtc) }, tx).ToList();

            var count = 0;
            foreach (var row in rows)
            {
                if (IsPlaceholder(row))
                {
                    continue;
                }

                Collapse(c, tx, row, SignalKey.ExpiredPlaceholder((SignalSource)row.Source), PrivacyClass.Ignored, ExpiredDisplayName);
                count++;
            }

            return count;
        }, ct);

    private static bool IsPlaceholder(SignalRow row) =>
        row.Process.Length == 0 && row.Key is SignalKey.PrivateKey or SignalKey.ExpiredKey;

    /// <summary>
    /// Moves every span of <paramref name="row"/> to the placeholder, merges overlaps there, then deletes the
    /// signal with its labels, assignments and suggestions.
    /// </summary>
    private static void Collapse(SqliteConnection c, SqliteTransaction tx, SignalRow row, SignalKey placeholder, PrivacyClass privacy, string displayName)
    {
        var placeholderId = c.QuerySingleOrDefault<long?>(
            "SELECT id FROM signal WHERE source = @source AND process = @process AND key = @key",
            new { source = (long)placeholder.Source, process = placeholder.Process, key = placeholder.Key }, tx);

        if (placeholderId is { } existing)
        {
            c.Execute(
                "UPDATE signal SET privacy = @privacy, display_name = @displayName, attributes = '{}', " +
                "first_seen_utc = MIN(first_seen_utc, @first), last_seen_utc = MAX(last_seen_utc, @last) WHERE id = @id",
                new { id = existing, privacy = (long)privacy, displayName, first = row.FirstSeenUtc, last = row.LastSeenUtc }, tx);
        }
        else
        {
            placeholderId = c.ExecuteScalar<long>(
                "INSERT INTO signal (source, process, key, display_name, privacy, attributes, first_seen_utc, last_seen_utc) " +
                "VALUES (@source, @process, @key, @displayName, @privacy, '{}', @first, @last) RETURNING id",
                new
                {
                    source = (long)placeholder.Source,
                    process = placeholder.Process,
                    key = placeholder.Key,
                    displayName,
                    privacy = (long)privacy,
                    first = row.FirstSeenUtc,
                    last = row.LastSeenUtc,
                }, tx);
        }

        var target = placeholderId.Value;

        // The tracker no longer has an identity for the moved spans (the original signal is gone), so nothing would
        // ever stop them; close them at their last heartbeat so the placeholder does not accrue indefinitely.
        c.Execute("UPDATE span SET is_open = 0 WHERE signal_id = @id AND is_open = 1", new { id = row.Id }, tx);

        var ranges = c.Query<(long Kind, long Min, long Max)>(
            "SELECT kind, MIN(start_utc), MAX(end_utc) FROM span WHERE signal_id = @id GROUP BY kind",
            new { id = row.Id }, tx).ToList();

        c.Execute("UPDATE span SET signal_id = @target WHERE signal_id = @id", new { target, id = row.Id }, tx);

        foreach (var (kind, min, max) in ranges)
        {
            MergeSpans(c, tx, target, kind, min, max);
        }

        c.Execute("DELETE FROM label WHERE signal_id = @id", new { id = row.Id }, tx);
        c.Execute("DELETE FROM assignment WHERE signal_id = @id", new { id = row.Id }, tx);
        c.Execute("DELETE FROM suggestion WHERE signal_id = @id", new { id = row.Id }, tx);
        c.Execute("DELETE FROM signal WHERE id = @id", new { id = row.Id }, tx);
    }

    /// <summary>Merges overlapping or touching spans of one (signal, kind) inside [min, max] into single rows.</summary>
    internal static void MergeSpans(SqliteConnection c, SqliteTransaction tx, long signalId, long kind, long min, long max)
    {
        var spans = c.Query<(long Id, long Start, long End, long Open)>(
            "SELECT id, start_utc, end_utc, is_open FROM span " +
            "WHERE signal_id = @signalId AND kind = @kind AND end_utc >= @min AND start_utc <= @max ORDER BY start_utc, id",
            new { signalId, kind, min, max }, tx).ToList();

        var cluster = new List<(long Id, long Start, long End, long Open)>();
        foreach (var span in spans)
        {
            if (cluster.Count > 0 && span.Start > cluster.Max(s => s.End))
            {
                FlushCluster(c, tx, cluster);
                cluster.Clear();
            }

            cluster.Add(span);
        }

        FlushCluster(c, tx, cluster);

        // Defensive: the merge above leaves at most one open span per cluster; make sure only one remains overall.
        var open = c.Query<long>(
            "SELECT id FROM span WHERE signal_id = @signalId AND kind = @kind AND is_open = 1 ORDER BY end_utc DESC, id DESC",
            new { signalId, kind }, tx).ToList();
        if (open.Count > 1)
        {
            c.Execute("UPDATE span SET is_open = 0 WHERE id IN @ids", new { ids = open.Skip(1).ToList() }, tx);
        }
    }

    private static void FlushCluster(SqliteConnection c, SqliteTransaction tx, List<(long Id, long Start, long End, long Open)> cluster)
    {
        if (cluster.Count < 2)
        {
            return;
        }

        var anyOpen = cluster.Any(s => s.Open != 0);
        var survivor = anyOpen ? cluster.First(s => s.Open != 0) : cluster[0];
        var others = cluster.Where(s => s.Id != survivor.Id).Select(s => s.Id).ToList();

        // Delete first so re-opening the survivor never collides with the open-span unique index.
        c.Execute("DELETE FROM span WHERE id IN @ids", new { ids = others }, tx);
        c.Execute(
            "UPDATE span SET start_utc = @start, end_utc = @end, is_open = @open WHERE id = @id",
            new { id = survivor.Id, start = cluster.Min(s => s.Start), end = cluster.Max(s => s.End), open = anyOpen ? 1L : 0L }, tx);
    }

    private static long FloorDiv(long a, long b) => a >= 0 ? a / b : -((-a + b - 1) / b);

    /// <summary>One ApplyAsync step with prepared, re-used commands (the hot path, every ~2 s).</summary>
    private sealed class ApplyBatch : IDisposable
    {
        private readonly long _at;
        private readonly Dictionary<SignalKey, Stored> _cache = [];
        private readonly SqliteCommand _find;
        private readonly SqliteCommand _insertSignal;
        private readonly SqliteCommand _updateSignal;
        private readonly SqliteCommand _touchSignal;
        private readonly SqliteCommand _stopSpan;
        private readonly SqliteCommand _openSpan;
        private readonly SqliteConnection _connection;
        private readonly SqliteTransaction _tx;

        public ApplyBatch(SqliteConnection connection, SqliteTransaction tx, long at)
        {
            _connection = connection;
            _tx = tx;
            _at = at;
            _find = Prepare(
                "SELECT id, privacy, attributes FROM signal WHERE source = $source AND process = $process AND key = $key",
                "$source", "$process", "$key");
            _insertSignal = Prepare(
                "INSERT INTO signal (source, process, key, display_name, privacy, attributes, first_seen_utc, last_seen_utc) " +
                "VALUES ($source, $process, $key, $display, $privacy, $attributes, $first, $last) RETURNING id",
                "$source", "$process", "$key", "$display", "$privacy", "$attributes", "$first", "$last");
            _updateSignal = Prepare(
                "UPDATE signal SET display_name = $display, privacy = $privacy, attributes = $attributes, " +
                "last_seen_utc = MAX(last_seen_utc, $last) WHERE id = $id",
                "$display", "$privacy", "$attributes", "$last", "$id");
            _touchSignal = Prepare("UPDATE signal SET last_seen_utc = MAX(last_seen_utc, $last) WHERE id = $id", "$last", "$id");
            _stopSpan = Prepare(
                "UPDATE span SET end_utc = MAX(start_utc, $end), is_open = 0 WHERE signal_id = $id AND kind = $kind AND is_open = 1",
                "$end", "$id", "$kind");
            _openSpan = Prepare(
                "INSERT INTO span (signal_id, kind, start_utc, end_utc, is_open) SELECT $id, $kind, $start, $start, 1 " +
                "WHERE NOT EXISTS (SELECT 1 FROM span WHERE signal_id = $id AND kind = $kind AND is_open = 1)",
                "$id", "$kind", "$start");
        }

        public void Run(SpanDelta delta)
        {
            // 1. Stops. Stopping a span that is not open (or of an unknown signal) is a no-op.
            foreach (var stop in delta.Stopped)
            {
                var stored = Lookup(stop.Identity);
                if (stored is null)
                {
                    continue;
                }

                var end = DbConvert.ToMs(stop.EndUtc);
                Exec(_stopSpan, end, stored.Id, (long)stop.Kind);
                Exec(_touchSignal, end, stored.Id);
            }

            // 2. Signal upserts (attribute updates, then the signals of started spans), then span starts.
            foreach (var update in delta.AttributeUpdates)
            {
                Upsert(update, _at);
            }

            foreach (var start in delta.Started)
            {
                var startMs = DbConvert.ToMs(start.StartUtc);
                var id = Upsert(start.Signal, startMs);
                Exec(_openSpan, id, (long)start.Kind, startMs);
            }

            // 3. Heartbeat: extend every open span and refresh the signals behind them.
            ExecSql("UPDATE span SET end_utc = $at WHERE is_open = 1 AND end_utc < $at");
            ExecSql("UPDATE signal SET last_seen_utc = $at WHERE last_seen_utc < $at AND id IN (SELECT signal_id FROM span WHERE is_open = 1)");

            // 4. Session state.
            ApplySessionState(delta.State, delta.Discontinuity);
        }

        private void ApplySessionState(SessionState state, bool discontinuity)
        {
            long? openId = null;
            long openState = 0;
            using (var cmd = Create("SELECT id, state FROM session_state WHERE is_open = 1 ORDER BY id DESC LIMIT 1"))
            using (var reader = cmd.ExecuteReader())
            {
                if (reader.Read())
                {
                    openId = reader.GetInt64(0);
                    openState = reader.GetInt64(1);
                }
            }

            if (openId is { } id && openState == (long)state && !discontinuity)
            {
                using var extend = Create("UPDATE session_state SET end_utc = MAX(end_utc, $at) WHERE id = $id");
                extend.Parameters.AddWithValue("$id", id);
                extend.ExecuteNonQuery();
                return;
            }

            if (openId is not null)
            {
                // Closed at the existing end across a discontinuity, else at AtUtc.
                ExecSql(discontinuity
                    ? "UPDATE session_state SET is_open = 0 WHERE is_open = 1"
                    : "UPDATE session_state SET end_utc = MAX(start_utc, $at), is_open = 0 WHERE is_open = 1");
            }

            using var insert = Create("INSERT INTO session_state (state, start_utc, end_utc, is_open) VALUES ($state, $at, $at, 1)");
            insert.Parameters.AddWithValue("$state", (long)state);
            insert.ExecuteNonQuery();
        }

        private long Upsert(NormalizedSignal signal, long seenMs)
        {
            var identity = signal.Identity;
            var lastSeen = Math.Max(seenMs, _at);
            var stored = Lookup(identity);
            if (stored is null)
            {
                var attributes = new Dictionary<string, string>(signal.Attributes, StringComparer.Ordinal);
                var newId = (long)ExecScalar(_insertSignal,
                    (long)identity.Source, identity.Process ?? "", identity.Key ?? "", signal.DisplayName ?? "", (long)signal.Privacy,
                    DbConvert.AttributesToJson(attributes), seenMs, lastSeen)!;
                _cache[identity] = new Stored(newId, signal.Privacy, attributes);
                return newId;
            }

            foreach (var (k, v) in signal.Attributes)
            {
                stored.Attributes[k] = v;
            }

            // An incoming Unknown never overwrites a stored classification (the user may have triaged the signal);
            // a different non-Unknown value comes from a gate rule and wins.
            if (signal.Privacy != PrivacyClass.Unknown)
            {
                stored.Privacy = signal.Privacy;
            }

            Exec(_updateSignal, signal.DisplayName ?? "", (long)stored.Privacy, DbConvert.AttributesToJson(stored.Attributes), lastSeen, stored.Id);
            return stored.Id;
        }

        private Stored? Lookup(SignalKey identity)
        {
            if (_cache.TryGetValue(identity, out var cached))
            {
                return cached;
            }

            Bind(_find, (long)identity.Source, identity.Process ?? "", identity.Key ?? "");
            using var reader = _find.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            var stored = new Stored(reader.GetInt64(0), (PrivacyClass)reader.GetInt64(1), DbConvert.AttributesFromJson(reader.GetString(2)));
            _cache[identity] = stored;
            return stored;
        }

        /// <summary>Creates a command; ad-hoc commands (not prepared ones) always get <c>$at</c> bound when they use it.</summary>
        private SqliteCommand Create(string sql, bool bindAt = true)
        {
            var cmd = _connection.CreateCommand();
            cmd.Transaction = _tx;
            cmd.CommandText = sql;
            if (bindAt && System.Text.RegularExpressions.Regex.IsMatch(sql, @"\$at\b"))
            {
                cmd.Parameters.AddWithValue("$at", _at);
            }

            return cmd;
        }

        private void ExecSql(string sql)
        {
            using var cmd = Create(sql);
            cmd.ExecuteNonQuery();
        }

        private SqliteCommand Prepare(string sql, params string[] parameters)
        {
            var cmd = Create(sql, bindAt: false);
            foreach (var p in parameters)
            {
                cmd.Parameters.Add(new SqliteParameter { ParameterName = p });
            }

            cmd.Prepare();
            return cmd;
        }

        private static void Bind(SqliteCommand cmd, params object[] values)
        {
            for (var i = 0; i < values.Length; i++)
            {
                cmd.Parameters[i].Value = values[i];
            }
        }

        private static void Exec(SqliteCommand cmd, params object[] values)
        {
            Bind(cmd, values);
            cmd.ExecuteNonQuery();
        }

        private static object? ExecScalar(SqliteCommand cmd, params object[] values)
        {
            Bind(cmd, values);
            return cmd.ExecuteScalar();
        }

        public void Dispose()
        {
            _find.Dispose();
            _insertSignal.Dispose();
            _updateSignal.Dispose();
            _touchSignal.Dispose();
            _stopSpan.Dispose();
            _openSpan.Dispose();
        }

        private sealed class Stored(long id, PrivacyClass privacy, Dictionary<string, string> attributes)
        {
            public long Id { get; } = id;
            public PrivacyClass Privacy { get; set; } = privacy;
            public Dictionary<string, string> Attributes { get; } = attributes;
        }
    }

    private sealed class SpanRow
    {
        public long Id { get; set; }
        public long SignalId { get; set; }
        public long Kind { get; set; }
        public long StartUtc { get; set; }
        public long EndUtc { get; set; }

        public Span ToModel() => new(Id, SignalId, (SpanKind)Kind, DbConvert.FromMs(StartUtc), DbConvert.FromMs(EndUtc));
    }

    private sealed class SessionRow
    {
        public long Id { get; set; }
        public long State { get; set; }
        public long StartUtc { get; set; }
        public long EndUtc { get; set; }
    }

    private sealed class UsageRow
    {
        public long SignalId { get; set; }
        public long Kind { get; set; }
        public long StartUtc { get; set; }
        public long EndUtc { get; set; }
        public long LastSeenUtc { get; set; }
    }

    internal sealed class SignalRow
    {
        public long Id { get; set; }
        public long Source { get; set; }
        public string Process { get; set; } = "";
        public string Key { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public long Privacy { get; set; }
        public string Attributes { get; set; } = "{}";
        public long FirstSeenUtc { get; set; }
        public long LastSeenUtc { get; set; }

        public Signal ToModel() => new()
        {
            Id = Id,
            Identity = new SignalKey((SignalSource)Source, Process, Key),
            DisplayName = DisplayName,
            Privacy = (PrivacyClass)Privacy,
            Attributes = DbConvert.AttributesFromJson(Attributes).ToFrozenDictionary(StringComparer.Ordinal),
            FirstSeenUtc = DbConvert.FromMs(FirstSeenUtc),
            LastSeenUtc = DbConvert.FromMs(LastSeenUtc),
        };
    }
}

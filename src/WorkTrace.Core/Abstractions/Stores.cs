using WorkTrace.Core.Model;

namespace WorkTrace.Core.Abstractions;

/// <summary>Creates/migrates the database and recovers from an unclean shutdown. Call once at startup.</summary>
public interface IStorageInitializer
{
    /// <summary>
    /// Applies pending schema migrations, then closes spans and session-state rows left open by a crash
    /// (they keep their last heartbeat as the end).
    /// </summary>
    Task InitializeAsync(CancellationToken ct = default);
}

/// <summary>Signals, spans and session states.</summary>
public interface ITrackingStore
{
    /// <summary>Applies one tracker step atomically. See <see cref="SpanDelta"/> for the exact order.</summary>
    Task ApplyAsync(SpanDelta delta, CancellationToken ct = default);

    /// <summary>Spans overlapping [fromUtc, toUtc), not clipped.</summary>
    Task<IReadOnlyList<Span>> GetSpansAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);

    /// <summary>Session-state rows overlapping [fromUtc, toUtc), not clipped.</summary>
    Task<IReadOnlyList<SessionStateSpan>> GetSessionStatesAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);

    Task<IReadOnlyList<Signal>> GetAllSignalsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<Signal>> GetSignalsAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default);

    Task<Signal?> FindSignalAsync(long id, CancellationToken ct = default);

    /// <summary>Per-signal focused/present totals inside [fromUtc, toUtc) (spans clipped to the range).</summary>
    Task<IReadOnlyList<SignalUsage>> GetUsageAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);

    /// <summary>Sets Unknown / Business / Ignored. For Private use <see cref="ScrubSignalAsync"/>.</summary>
    Task SetPrivacyAsync(long signalId, PrivacyClass privacy, CancellationToken ct = default);

    /// <summary>
    /// Retroactive privacy purge: re-points the signal's spans to the per-source private placeholder
    /// (merging overlaps so the unique open-span rule holds), then deletes the signal together with its labels,
    /// assignments and suggestions. Durations survive, content does not.
    /// </summary>
    Task ScrubSignalAsync(long signalId, CancellationToken ct = default);

    /// <summary>
    /// Retention: every signal with Privacy Unknown and LastSeenUtc before <paramref name="olderThanUtc"/>
    /// collapses into the per-source expired placeholder the same way as a scrub. Returns the number collapsed.
    /// </summary>
    Task<int> ExpireUnknownAsync(DateTimeOffset olderThanUtc, CancellationToken ct = default);
}

public interface ITopicStore
{
    Task<IReadOnlyList<Topic>> GetAllAsync(CancellationToken ct = default);
    Task<Topic?> FindAsync(long id, CancellationToken ct = default);
    /// <summary>Returns the created topic with Id and CreatedUtc set.</summary>
    Task<Topic> CreateAsync(Topic topic, CancellationToken ct = default);
    Task UpdateAsync(Topic topic, CancellationToken ct = default);
    /// <summary>
    /// Deletes a topic that is not referenced by any label, rule, pin, manual entry, suggestion or child topic.
    /// Throws <see cref="InvalidOperationException"/> otherwise; referenced topics are archived instead.
    /// </summary>
    Task DeleteAsync(long id, CancellationToken ct = default);
}

public interface IRuleStore
{
    /// <summary>All rules ordered by Priority, then Id.</summary>
    Task<IReadOnlyList<Rule>> GetAllAsync(CancellationToken ct = default);
    Task<Rule> CreateAsync(Rule rule, CancellationToken ct = default);
    Task UpdateAsync(Rule rule, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

public interface ILabelStore
{
    Task<IReadOnlyList<Label>> GetAllAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Label>> GetForSignalAsync(long signalId, CancellationToken ct = default);
    /// <summary>Creating an unscoped label replaces an existing unscoped label of the same signal.</summary>
    Task<Label> CreateAsync(Label label, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

public interface IAssignmentStore
{
    Task<IReadOnlyList<Assignment>> GetAllAsync(CancellationToken ct = default);
    /// <summary>Replaces the whole materialized set in one transaction.</summary>
    Task ReplaceAllAsync(IReadOnlyList<Assignment> assignments, CancellationToken ct = default);
}

public interface ISuggestionStore
{
    Task<IReadOnlyList<Suggestion>> GetAsync(SuggestionStatus status, CancellationToken ct = default);
    Task<Suggestion?> FindAsync(long id, CancellationToken ct = default);
    /// <summary>
    /// Inserts the suggestion unless one with the same DedupKey exists in any status
    /// (so rejected proposals are not raised again). Returns true when inserted.
    /// </summary>
    Task<bool> AddIfNewAsync(Suggestion suggestion, CancellationToken ct = default);
    Task SetStatusAsync(long id, SuggestionStatus status, CancellationToken ct = default);
}

public interface IPinStore
{
    /// <summary>Pins overlapping [fromUtc, toUtc); an active pin overlaps everything after its start.</summary>
    Task<IReadOnlyList<Pin>> GetAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);
    Task<IReadOnlyList<Pin>> GetActiveAsync(CancellationToken ct = default);
    /// <summary>Starts a pin; when the topic already has an active pin that pin is returned unchanged.</summary>
    Task<Pin> StartAsync(long topicId, string? note, DateTimeOffset atUtc, CancellationToken ct = default);
    Task StopAsync(long id, DateTimeOffset atUtc, CancellationToken ct = default);
}

public interface IManualEntryStore
{
    /// <summary>Entries overlapping [fromUtc, toUtc); a running entry overlaps everything after its start.</summary>
    Task<IReadOnlyList<ManualEntry>> GetAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);
    /// <summary>The running manual timer, if any. At most one entry runs at a time.</summary>
    Task<ManualEntry?> GetRunningAsync(CancellationToken ct = default);
    /// <summary>Creating a running entry while another one runs throws <see cref="InvalidOperationException"/>.</summary>
    Task<ManualEntry> CreateAsync(ManualEntry entry, CancellationToken ct = default);
    Task UpdateAsync(ManualEntry entry, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

public interface ISettingsStore
{
    /// <summary>Returns defaults when nothing was saved yet.</summary>
    Task<TrackerSettings> GetAsync(CancellationToken ct = default);
    Task SaveAsync(TrackerSettings settings, CancellationToken ct = default);
}

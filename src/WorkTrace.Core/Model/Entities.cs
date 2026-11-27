using System.Text.Json;
using System.Text.Json.Serialization;

namespace WorkTrace.Core.Model;

/// <summary>A node of the billing tree: Client -> Project -> Task. Any depth is allowed.</summary>
public sealed record Topic
{
    public long Id { get; init; }
    public long? ParentId { get; init; }
    public required string Name { get; init; }
    /// <summary>Optional short code used in exports (e.g. a client or order number).</summary>
    public string? Code { get; init; }
    public bool Billable { get; init; } = true;
    /// <summary>Per-topic override of <see cref="TrackerSettings.DecayMinutes"/>; null uses the global value.</summary>
    public int? DecayMinutes { get; init; }
    public string? Color { get; init; }
    public bool Archived { get; init; }
    /// <summary>Free-form "what is this / why" notes. Also used as weak training text for the topic.</summary>
    public string? Notes { get; init; }
    public DateTimeOffset CreatedUtc { get; init; }
}

/// <summary>
/// The user's explicit decision that a signal belongs to a topic. The primary training data.
/// When FromUtc/ToUtc are set the label applies only inside that period (the same generic window used for
/// different topics at different times) and overrides the signal's unscoped assignment there.
/// </summary>
public sealed record Label
{
    public long Id { get; init; }
    public required long SignalId { get; init; }
    public required long TopicId { get; init; }
    /// <summary>The user's "what is it for / why" note.</summary>
    public string? Note { get; init; }
    public DateTimeOffset? FromUtc { get; init; }
    public DateTimeOffset? ToUtc { get; init; }
    public DateTimeOffset CreatedUtc { get; init; }

    [JsonIgnore]
    public bool IsScoped => FromUtc is not null || ToUtc is not null;
}

/// <summary>
/// A deterministic pattern. AssignTopic rules classify stored signals; MarkPrivate / Ignore / MarkBusiness rules
/// form the privacy gate and run on raw signals before anything is stored.
/// Lower <see cref="Priority"/> runs first; ties break by Id.
/// </summary>
public sealed record Rule
{
    public long Id { get; init; }
    public required RuleAction Action { get; init; }
    /// <summary>Required when Action is AssignTopic, otherwise null.</summary>
    public long? TopicId { get; init; }
    /// <summary>Restricts the rule to one source; null matches every source.</summary>
    public SignalSource? Source { get; init; }
    public required RuleField Field { get; init; }
    public required MatchType Match { get; init; }
    public required string Pattern { get; init; }
    public int Priority { get; init; } = 100;
    public RuleOrigin Origin { get; init; } = RuleOrigin.Manual;
    public bool Enabled { get; init; } = true;
    public string? Note { get; init; }
    public DateTimeOffset CreatedUtc { get; init; }
}

/// <summary>
/// The resolved classification of a signal (materialized, recomputed whenever labels, rules or the model change).
/// One unscoped row per signal, plus zero or more time-scoped rows that override it inside [FromUtc, ToUtc).
/// </summary>
public sealed record Assignment
{
    public required long SignalId { get; init; }
    public required Disposition Disposition { get; init; }
    /// <summary>Set when Disposition is Topic.</summary>
    public long? TopicId { get; init; }
    public AssignmentMethod Method { get; init; }
    /// <summary>1.0 for labels and rules; the model probability otherwise.</summary>
    public double Confidence { get; init; } = 1.0;
    public long? RuleId { get; init; }
    public DateTimeOffset? FromUtc { get; init; }
    public DateTimeOffset? ToUtc { get; init; }

    [JsonIgnore]
    public bool IsScoped => FromUtc is not null || ToUtc is not null;
}

/// <summary>"I am waiting on this": keeps a topic active in the background without the decay limit.</summary>
public sealed record Pin
{
    public long Id { get; init; }
    public required long TopicId { get; init; }
    public required DateTimeOffset StartUtc { get; init; }
    /// <summary>Null while the pin is active.</summary>
    public DateTimeOffset? EndUtc { get; init; }
    public string? Note { get; init; }
}

/// <summary>
/// Off-computer work (soldering, assembly, a phone call) or a resolved gap.
/// Accrues regardless of the computer's session state, including a locked screen.
/// </summary>
public sealed record ManualEntry
{
    public long Id { get; init; }
    /// <summary>Null marks a break: it only dismisses the gap and accrues nothing.</summary>
    public long? TopicId { get; init; }
    public required DateTimeOffset StartUtc { get; init; }
    /// <summary>Null while the manual timer is running.</summary>
    public DateTimeOffset? EndUtc { get; init; }
    /// <summary>Optional kind of activity: "lutowanie", "montaż", "pomiary", "telefon".</summary>
    public string? Activity { get; init; }
    public string? Note { get; init; }
    public ManualEntryOrigin Origin { get; init; } = ManualEntryOrigin.Retro;

    [JsonIgnore]
    public bool IsRunning => EndUtc is null;
}

/// <summary>A proposal waiting for the user's decision. Never applied automatically.</summary>
public sealed record Suggestion
{
    public long Id { get; init; }
    public required SuggestionKind Kind { get; init; }
    /// <summary>Proposed topic; null for an AssignGroup suggestion that only groups unknown signals.</summary>
    public long? TopicId { get; init; }
    /// <summary>Set for AssignSignal.</summary>
    public long? SignalId { get; init; }
    /// <summary>JSON payload, see <see cref="SuggestionPayload"/>. "{}" when the kind needs none.</summary>
    public string PayloadJson { get; init; } = "{}";
    public double Confidence { get; init; }
    /// <summary>Short human-readable reason shown to the user (Polish).</summary>
    public string Evidence { get; init; } = "";
    public SuggestionStatus Status { get; init; } = SuggestionStatus.Pending;
    /// <summary>Stable key so the same proposal is not created twice or re-raised after a rejection.</summary>
    public required string DedupKey { get; init; }
    public DateTimeOffset CreatedUtc { get; init; }
}

/// <summary>Payload of a <see cref="SuggestionKind.NewRule"/> suggestion.</summary>
/// <param name="Support">Number of confirmed signals matching the pattern.</param>
/// <param name="Purity">Fraction of those signals that belong to the proposed topic.</param>
public sealed record NewRulePayload(Rule Rule, int Support, double Purity);

/// <summary>Payload of a <see cref="SuggestionKind.AssignGroup"/> suggestion.</summary>
/// <param name="Field">Attribute key (<see cref="AttrKeys"/>) or "token".</param>
public sealed record AssignGroupPayload(string Field, string Value, IReadOnlyList<long> SignalIds, double TotalFocusedSeconds);

public static class SuggestionPayload
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize<T>(T payload) => JsonSerializer.Serialize(payload, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

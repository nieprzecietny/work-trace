namespace WorkTrace.Core.Model;

/// <summary>What the classifier, the rule miner and the grouper see of one signal.</summary>
/// <param name="Text">The signal's display text.</param>
/// <param name="Tokens">Tokens of the text and attribute values (see <c>Tokenizer</c>).</param>
/// <param name="ContextTokens">Tokens describing co-present context, e.g. "vpn:acme-vpn", "share:fs01".</param>
public sealed record SignalFeatures(
    SignalSource Source,
    string Process,
    string Text,
    IReadOnlyDictionary<string, string> Attributes,
    IReadOnlyList<string> Tokens,
    IReadOnlyList<string> ContextTokens);

public sealed record TrainingExample(SignalFeatures Features, long TopicId, float Weight = 1f);

public sealed record ScoredTopic(long TopicId, double Score);

/// <param name="Confidence">Probability of the winning topic (0..1).</param>
/// <param name="Top">Best candidates, highest score first; includes the winner.</param>
public sealed record TopicPrediction(long TopicId, double Confidence, IReadOnlyList<ScoredTopic> Top);

public sealed record ModelInfo(
    DateTimeOffset TrainedUtc,
    int Examples,
    int Topics,
    double? CrossValidatedAccuracy);

/// <param name="SkippedReason">Why no model was trained (too few topics or examples); null when trained.</param>
public sealed record TrainingReport(bool Trained, string? SkippedReason, ModelInfo? Info);

/// <summary>Unassigned signals that share one key; shown in triage so they can be assigned with one click.</summary>
/// <param name="Field">Attribute key (<see cref="AttrKeys"/>) or "token".</param>
public sealed record SignalGroup(string Field, string Value, IReadOnlyList<long> SignalIds, TimeSpan TotalFocused);

public sealed record MiningInput
{
    /// <summary>Signals with a confirmed assignment (label or rule) and their features.</summary>
    public required IReadOnlyDictionary<long, SignalFeatures> Features { get; init; }

    /// <summary>Confirmed assignments only: Method is Label or Rule, Disposition is Topic.</summary>
    public required IReadOnlyList<Assignment> Confirmed { get; init; }

    /// <summary>Existing rules, so the miner does not propose duplicates.</summary>
    public IReadOnlyList<Rule> ExistingRules { get; init; } = [];

    public required TrackerSettings Settings { get; init; }
}

public sealed record PropagationInput
{
    public required IReadOnlyList<Signal> Signals { get; init; }
    public required IReadOnlyList<Assignment> Assignments { get; init; }
    /// <summary>Focused and present spans of the analysed period.</summary>
    public required IReadOnlyList<Span> Spans { get; init; }
    public required TrackerSettings Settings { get; init; }
}

public sealed record ClassificationInput
{
    public required IReadOnlyList<Signal> Signals { get; init; }
    public IReadOnlyList<Label> Labels { get; init; } = [];
    public IReadOnlyList<Rule> Rules { get; init; } = [];
    /// <summary>Context tokens per signal id (may be missing for a signal).</summary>
    public IReadOnlyDictionary<long, IReadOnlyList<string>> ContextTokens { get; init; }
        = new Dictionary<long, IReadOnlyList<string>>();
    public required TrackerSettings Settings { get; init; }
}

/// <param name="Assignments">Complete replacement set: one unscoped row per input signal plus scoped rows from scoped labels.</param>
/// <param name="Suggestions">Model predictions between the suggest and auto thresholds.</param>
public sealed record ClassificationOutput(
    IReadOnlyList<Assignment> Assignments,
    IReadOnlyList<Suggestion> Suggestions);

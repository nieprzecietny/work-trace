using WorkTrace.Core.Model;

namespace WorkTrace.Core.Abstractions;

/// <summary>The privacy gate's configuration for one normalization pass.</summary>
/// <param name="GateRules">Enabled MarkPrivate / Ignore / MarkBusiness rules ordered by Priority, then Id.</param>
/// <param name="PrivateMode">When true every signal becomes the private placeholder.</param>
public sealed record PrivacyPolicy(IReadOnlyList<Rule> GateRules, bool PrivateMode)
{
    public static PrivacyPolicy Empty { get; } = new([], false);
}

/// <summary>What rules are matched against.</summary>
/// <param name="Text">Raw title at the privacy gate; display name for stored signals.</param>
public sealed record SignalFacts(
    SignalSource Source,
    string Process,
    string Text,
    IReadOnlyDictionary<string, string> Attributes);

/// <summary>
/// Privacy gate + normalization: turns a raw signal into something safe to persist.
/// Order: private mode / private window -> placeholder; extract attributes; gate rules (first match wins:
/// MarkPrivate -> placeholder, Ignore -> Ignored, MarkBusiness -> Business); otherwise the hybrid default:
/// Window and BrowserTab are Unknown, every other source is Business.
/// A Window signal of a browser process never carries the page title (that would leak the active tab).
/// </summary>
public interface ISignalNormalizer
{
    /// <summary>Returns null to drop pure noise (empty titles, shell and system windows).</summary>
    NormalizedSignal? Normalize(RawSignal raw, PrivacyPolicy policy);
}

public interface IRuleMatcher
{
    /// <summary>True when the rule's Source filter, Field, Match and Pattern match. Ignores Enabled. Never throws; an invalid pattern never matches.</summary>
    bool IsMatch(Rule rule, SignalFacts facts);

    /// <summary>First enabled matching rule in the given order, or null.</summary>
    Rule? FirstMatch(IEnumerable<Rule> orderedRules, SignalFacts facts);

    /// <summary>Null when the rule is well-formed, otherwise a Polish error message for the UI.</summary>
    string? Validate(Rule rule);
}

public interface ISignalFeaturizer
{
    SignalFacts FactsOf(Signal signal);

    SignalFeatures Build(Signal signal, IReadOnlyList<string>? contextTokens = null);
}

/// <summary>
/// Resolves every signal: Private/Ignored privacy -> same disposition; label -> topic; AssignTopic rules;
/// model (auto threshold assigns, suggest threshold proposes). Signals with Privacy Unknown only get labels
/// and rules, never the model. Scoped labels produce scoped assignments.
/// </summary>
public interface IClassificationPipeline
{
    ClassificationOutput Classify(ClassificationInput input, ITopicClassifier? classifier);
}

/// <summary>Stateful: turns a stream of snapshots into span operations. Not thread-safe; one instance per capture loop.</summary>
public interface ISpanTracker
{
    SpanDelta Apply(Snapshot snapshot);

    /// <summary>Stops every open span (shutdown).</summary>
    SpanDelta Stop(DateTimeOffset atUtc);
}

public interface IAllocationEngine
{
    AllocationResult Allocate(AllocationInput input);
}

public interface IAllocationSummarizer
{
    /// <summary>Totals per bucket per local day. Slices crossing local midnight are split.</summary>
    IReadOnlyList<TopicTotal> Summarize(AllocationResult result, AllocationMode mode, TimeZoneInfo zone, RoundingRule rounding);
}

/// <summary>The local ML model: signal features -> topic.</summary>
public interface ITopicClassifier
{
    /// <summary>A trained model is loaded.</summary>
    bool IsReady { get; }

    ModelInfo? Info { get; }

    /// <summary>
    /// Trains and persists a new model, replacing the current one. Skips (keeping the current model) when
    /// there are fewer than two topics or too few examples per topic.
    /// </summary>
    TrainingReport Train(IReadOnlyList<TrainingExample> examples, TrackerSettings settings);

    /// <summary>Null when no model is ready.</summary>
    TopicPrediction? Predict(SignalFeatures features);
}

/// <summary>Proposes rules from confirmed assignments (support and purity thresholds from settings).</summary>
public interface IRuleMiner
{
    IReadOnlyList<Suggestion> Mine(MiningInput input);
}

/// <summary>Groups unassigned signals that share a strong key, most focused time first.</summary>
public interface ISignalGrouper
{
    IReadOnlyList<SignalGroup> Group(
        IReadOnlyDictionary<long, SignalFeatures> unassigned,
        IReadOnlyDictionary<long, SignalUsage> usage);
}

/// <summary>Proposes topics for unassigned signals that consistently co-occur with one topic. Suggestions only.</summary>
public interface IContextPropagator
{
    IReadOnlyList<Suggestion> Propose(PropagationInput input);
}

/// <summary>Derives context tokens per signal from co-present context signals (VPN, SMB share).</summary>
public interface IContextFeatureBuilder
{
    IReadOnlyDictionary<long, IReadOnlyList<string>> Build(IReadOnlyList<Signal> signals, IReadOnlyList<Span> spans);
}

/// <summary>
/// Extension point for an external advisor (e.g. an LLM). Not implemented.
/// An implementation only ever receives signals whose Privacy is Business.
/// </summary>
public interface ISuggestionSource
{
    string Name { get; }

    Task<IReadOnlyList<Suggestion>> ProposeAsync(
        IReadOnlyList<Signal> businessSignals,
        IReadOnlyList<Topic> topics,
        CancellationToken ct);
}

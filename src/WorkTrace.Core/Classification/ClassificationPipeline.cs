using System.Globalization;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Core.Classification;

/// <summary>
/// Resolves every input signal (design section 5):
/// <list type="number">
/// <item>Privacy Private or Ignored -> the same disposition (no labels, rules or model). A placeholder that is
/// not private (the expired placeholder) is Unassigned.</item>
/// <item>Unscoped label -> topic (method Label; the newest label wins, then the highest Id). Scoped labels add one
/// scoped assignment each, whatever decided the unscoped row.</item>
/// <item>First matching enabled AssignTopic rule in Priority, Id order -> topic (method Rule, RuleId set).</item>
/// <item>Model, only for Privacy Business and a ready classifier: confidence >= ModelAutoThreshold assigns
/// (method Model, Confidence = probability); >= ModelSuggestThreshold creates an AssignSignal suggestion with
/// dedup key <c>assign:{signalId}:{topicId}</c>.</item>
/// <item>Otherwise Unassigned (method None, confidence 0).</item>
/// </list>
/// Output: one unscoped row per input signal followed by its scoped rows (ordered by FromUtc).
/// </summary>
public sealed class ClassificationPipeline : IClassificationPipeline
{
    private readonly IRuleMatcher matcher;
    private readonly ISignalFeaturizer featurizer;
    private readonly IClock clock;

    public ClassificationPipeline(IRuleMatcher matcher, ISignalFeaturizer featurizer, IClock? clock = null)
    {
        this.matcher = matcher ?? throw new ArgumentNullException(nameof(matcher));
        this.featurizer = featurizer ?? throw new ArgumentNullException(nameof(featurizer));
        this.clock = clock ?? new SystemClock();
    }

    /// <summary>Dedup key of a model suggestion.</summary>
    public static string AssignDedupKey(long signalId, long topicId) =>
        string.Create(CultureInfo.InvariantCulture, $"assign:{signalId}:{topicId}");

    public ClassificationOutput Classify(ClassificationInput input, ITopicClassifier? classifier)
    {
        ArgumentNullException.ThrowIfNull(input);
        var settings = input.Settings ?? new TrackerSettings();
        var labelsBySignal = (input.Labels ?? [])
            .GroupBy(label => label.SignalId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var rules = (input.Rules ?? [])
            .Where(rule => rule.Action == RuleAction.AssignTopic && rule.TopicId is not null && rule.Enabled)
            .OrderBy(rule => rule.Priority)
            .ThenBy(rule => rule.Id)
            .ToList();
        var modelReady = classifier is { IsReady: true };
        var now = clock.UtcNow;

        var assignments = new List<Assignment>(input.Signals.Count);
        var suggestions = new List<Suggestion>();

        foreach (var signal in input.Signals)
        {
            if (signal.Privacy is PrivacyClass.Private or PrivacyClass.Ignored)
            {
                assignments.Add(new Assignment
                {
                    SignalId = signal.Id,
                    Disposition = signal.Privacy == PrivacyClass.Private ? Disposition.Private : Disposition.Ignored,
                    Method = AssignmentMethod.None,
                    Confidence = 1.0,
                });
                continue;
            }

            if (signal.Identity.IsPlaceholder)
            {
                assignments.Add(Unassigned(signal.Id));
                continue;
            }

            labelsBySignal.TryGetValue(signal.Id, out var labels);
            labels ??= [];

            assignments.Add(ResolveUnscoped(signal, labels, rules, modelReady ? classifier : null, input, settings, now, suggestions));

            foreach (var scoped in labels.Where(label => label.IsScoped).OrderBy(label => label.FromUtc ?? DateTimeOffset.MinValue).ThenBy(label => label.Id))
            {
                assignments.Add(new Assignment
                {
                    SignalId = signal.Id,
                    Disposition = Disposition.Topic,
                    TopicId = scoped.TopicId,
                    Method = AssignmentMethod.Label,
                    Confidence = 1.0,
                    FromUtc = scoped.FromUtc,
                    ToUtc = scoped.ToUtc,
                });
            }
        }

        return new ClassificationOutput(assignments, suggestions);
    }

    private Assignment ResolveUnscoped(
        Signal signal,
        List<Label> labels,
        List<Rule> rules,
        ITopicClassifier? classifier,
        ClassificationInput input,
        TrackerSettings settings,
        DateTimeOffset now,
        List<Suggestion> suggestions)
    {
        var label = labels
            .Where(candidate => !candidate.IsScoped)
            .OrderByDescending(candidate => candidate.CreatedUtc)
            .ThenByDescending(candidate => candidate.Id)
            .FirstOrDefault();
        if (label is not null)
        {
            return new Assignment
            {
                SignalId = signal.Id,
                Disposition = Disposition.Topic,
                TopicId = label.TopicId,
                Method = AssignmentMethod.Label,
                Confidence = 1.0,
            };
        }

        if (rules.Count > 0 && matcher.FirstMatch(rules, featurizer.FactsOf(signal)) is { } rule)
        {
            return new Assignment
            {
                SignalId = signal.Id,
                Disposition = Disposition.Topic,
                TopicId = rule.TopicId,
                Method = AssignmentMethod.Rule,
                Confidence = 1.0,
                RuleId = rule.Id,
            };
        }

        if (classifier is null || signal.Privacy != PrivacyClass.Business)
        {
            return Unassigned(signal.Id);
        }

        input.ContextTokens.TryGetValue(signal.Id, out var context);
        var prediction = classifier.Predict(featurizer.Build(signal, context));
        if (prediction is null || double.IsNaN(prediction.Confidence))
        {
            return Unassigned(signal.Id);
        }

        if (prediction.Confidence >= settings.ModelAutoThreshold)
        {
            return new Assignment
            {
                SignalId = signal.Id,
                Disposition = Disposition.Topic,
                TopicId = prediction.TopicId,
                Method = AssignmentMethod.Model,
                Confidence = prediction.Confidence,
            };
        }

        if (prediction.Confidence >= settings.ModelSuggestThreshold)
        {
            suggestions.Add(new Suggestion
            {
                Kind = SuggestionKind.AssignSignal,
                TopicId = prediction.TopicId,
                SignalId = signal.Id,
                Confidence = prediction.Confidence,
                Evidence = Evidence(prediction, settings),
                DedupKey = AssignDedupKey(signal.Id, prediction.TopicId),
                CreatedUtc = now,
            });
        }

        return Unassigned(signal.Id);
    }

    private static string Evidence(TopicPrediction prediction, TrackerSettings settings)
    {
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"Model przewiduje ten temat z pewnością {Percent(prediction.Confidence)}% (automatycznie od {Percent(settings.ModelAutoThreshold)}%).");
        var runnerUp = prediction.Top?.FirstOrDefault(candidate => candidate.TopicId != prediction.TopicId);
        return runnerUp is null
            ? text
            : text + string.Create(CultureInfo.InvariantCulture, $" Druga możliwość: {Percent(runnerUp.Score)}%.");
    }

    private static int Percent(double value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 100, MidpointRounding.AwayFromZero);

    private static Assignment Unassigned(long signalId) => new()
    {
        SignalId = signalId,
        Disposition = Disposition.Unassigned,
        Method = AssignmentMethod.None,
        Confidence = 0,
    };
}

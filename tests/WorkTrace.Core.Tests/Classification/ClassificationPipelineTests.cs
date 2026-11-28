using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Classification;
using WorkTrace.Core.Model;
using WorkTrace.Core.Rules;
using WorkTrace.Core.Signals;
using WorkTrace.Core.Tests.Signals;
using MatchType = WorkTrace.Core.Model.MatchType;

namespace WorkTrace.Core.Tests.Classification;

public sealed class ClassificationPipelineTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);

    private readonly ClassificationPipeline pipeline = new(new RuleMatcher(), new SignalFeaturizer(), new FixedClock(Now));

    private static Signal Rdp(long id, PrivacyClass privacy = PrivacyClass.Business) =>
        FeaturizerTests.Stored(id, SignalSource.Rdp, "mstsc", $"srv-acme-{id:00}", privacy, [(AttrKeys.Host, $"srv-acme-{id:00}")]);

    private static Rule AssignRule(long id, long topicId, string pattern, int priority = 100, bool enabled = true) => new()
    {
        Id = id,
        Action = RuleAction.AssignTopic,
        TopicId = topicId,
        Field = RuleField.Host,
        Match = MatchType.Prefix,
        Pattern = pattern,
        Priority = priority,
        Enabled = enabled,
    };

    private static Label L(long id, long signalId, long topicId, DateTimeOffset? from = null, DateTimeOffset? to = null, int minutes = 0) => new()
    {
        Id = id,
        SignalId = signalId,
        TopicId = topicId,
        FromUtc = from,
        ToUtc = to,
        CreatedUtc = Now.AddMinutes(minutes),
    };

    private ClassificationOutput Run(IReadOnlyList<Signal> signals, IReadOnlyList<Label>? labels = null, IReadOnlyList<Rule>? rules = null,
        ITopicClassifier? classifier = null, TrackerSettings? settings = null, IReadOnlyDictionary<long, IReadOnlyList<string>>? context = null)
    {
        var input = new ClassificationInput
        {
            Signals = signals,
            Labels = labels ?? [],
            Rules = rules ?? [],
            Settings = settings ?? new TrackerSettings(),
            ContextTokens = context ?? new Dictionary<long, IReadOnlyList<string>>(),
        };
        return pipeline.Classify(input, classifier);
    }

    private static Assignment Unscoped(ClassificationOutput output, long signalId) =>
        Assert.Single(output.Assignments, a => a.SignalId == signalId && !a.IsScoped);

    [Theory]
    [InlineData(PrivacyClass.Private, Disposition.Private)]
    [InlineData(PrivacyClass.Ignored, Disposition.Ignored)]
    public void Private_and_ignored_keep_their_disposition(PrivacyClass privacy, Disposition expected)
    {
        var classifier = new FakeClassifier(9, 0.99);
        var output = Run([Rdp(1, privacy)], [L(1, 1, 5), L(2, 1, 6, Now, Now.AddHours(1))], [AssignRule(1, 7, "srv")], classifier);

        var assignment = Assert.Single(output.Assignments);
        Assert.Equal(expected, assignment.Disposition);
        Assert.Null(assignment.TopicId);
        Assert.Equal(0, classifier.Calls);
        Assert.Empty(output.Suggestions);
    }

    [Fact]
    public void Unscoped_label_wins_over_rule_and_model()
    {
        var output = Run([Rdp(1)], [L(1, 1, 5)], [AssignRule(1, 7, "srv")], new FakeClassifier(9, 0.99));

        var assignment = Unscoped(output, 1);
        Assert.Equal(Disposition.Topic, assignment.Disposition);
        Assert.Equal(5, assignment.TopicId);
        Assert.Equal(AssignmentMethod.Label, assignment.Method);
        Assert.Equal(1.0, assignment.Confidence);
    }

    [Fact]
    public void Newest_unscoped_label_wins()
    {
        var output = Run([Rdp(1)], [L(1, 1, 5, minutes: 10), L(2, 1, 6, minutes: 20), L(3, 1, 8, minutes: 5)]);

        Assert.Equal(6, Unscoped(output, 1).TopicId);
    }

    [Fact]
    public void Scoped_labels_add_scoped_assignments()
    {
        var from1 = Now.AddHours(-3);
        var from2 = Now.AddHours(-1);
        var output = Run([Rdp(1)], [L(2, 1, 6, from2, Now), L(1, 1, 5, from1, from2)], [AssignRule(1, 7, "srv")]);

        Assert.Equal(3, output.Assignments.Count);
        var unscoped = Unscoped(output, 1);
        Assert.Equal(7, unscoped.TopicId);
        Assert.Equal(AssignmentMethod.Rule, unscoped.Method);
        var scoped = output.Assignments.Where(a => a.IsScoped).ToList();
        Assert.Equal([5L, 6L], scoped.Select(a => a.TopicId!.Value));
        Assert.Equal([from1, from2], scoped.Select(a => a.FromUtc!.Value));
        Assert.All(scoped, a => Assert.Equal(AssignmentMethod.Label, a.Method));
        Assert.Same(output.Assignments[0], unscoped);
    }

    [Fact]
    public void Scoped_label_alone_leaves_the_unscoped_row_unassigned()
    {
        var output = Run([Rdp(1, PrivacyClass.Unknown)], [L(1, 1, 5, Now, null)]);

        Assert.Equal(Disposition.Unassigned, Unscoped(output, 1).Disposition);
        Assert.Single(output.Assignments, a => a.IsScoped && a.TopicId == 5 && a.ToUtc is null);
    }

    [Fact]
    public void First_matching_rule_by_priority_then_id()
    {
        var rules = new[]
        {
            AssignRule(5, 50, "srv", priority: 200),
            AssignRule(4, 40, "srv-acme", priority: 100),
            AssignRule(3, 30, "srv-acme", priority: 100),
            AssignRule(1, 10, "srv", priority: 10, enabled: false),
            AssignRule(2, 20, "globex", priority: 1),
        };

        var assignment = Unscoped(Run([Rdp(1)], rules: rules), 1);

        Assert.Equal(30, assignment.TopicId);
        Assert.Equal(3, assignment.RuleId);
        Assert.Equal(AssignmentMethod.Rule, assignment.Method);
    }

    [Fact]
    public void Gate_rules_do_not_assign_topics()
    {
        var gate = new Rule { Id = 1, Action = RuleAction.MarkBusiness, Field = RuleField.Host, Match = MatchType.Prefix, Pattern = "srv" };

        Assert.Equal(Disposition.Unassigned, Unscoped(Run([Rdp(1)], rules: [gate]), 1).Disposition);
    }

    [Fact]
    public void Rules_apply_to_unknown_signals_but_the_model_does_not()
    {
        var classifier = new FakeClassifier(9, 0.99);
        var output = Run([Rdp(1, PrivacyClass.Unknown), Rdp(2, PrivacyClass.Unknown)], rules: [AssignRule(1, 7, "srv-acme-01")], classifier: classifier);

        Assert.Equal(7, Unscoped(output, 1).TopicId);
        Assert.Equal(Disposition.Unassigned, Unscoped(output, 2).Disposition);
        Assert.Equal(0, classifier.Calls);
    }

    [Theory]
    [InlineData(0.99, Disposition.Topic, false)]
    [InlineData(0.85, Disposition.Topic, false)]
    [InlineData(0.8499, Disposition.Unassigned, true)]
    [InlineData(0.50, Disposition.Unassigned, true)]
    [InlineData(0.4999, Disposition.Unassigned, false)]
    [InlineData(0.0, Disposition.Unassigned, false)]
    public void Model_thresholds(double confidence, Disposition expected, bool suggests)
    {
        var output = Run([Rdp(3)], classifier: new FakeClassifier(9, confidence));

        var assignment = Unscoped(output, 3);
        Assert.Equal(expected, assignment.Disposition);
        if (expected == Disposition.Topic)
        {
            Assert.Equal(9, assignment.TopicId);
            Assert.Equal(AssignmentMethod.Model, assignment.Method);
            Assert.Equal(confidence, assignment.Confidence);
        }
        else
        {
            Assert.Null(assignment.TopicId);
            Assert.Equal(AssignmentMethod.None, assignment.Method);
        }

        Assert.Equal(suggests, output.Suggestions.Count == 1);
    }

    [Fact]
    public void Model_suggestion_shape()
    {
        var classifier = new FakeClassifier(9, 0.62, runnerUp: (4, 0.21));
        var output = Run([Rdp(3)], classifier: classifier);

        var suggestion = Assert.Single(output.Suggestions);
        Assert.Equal(SuggestionKind.AssignSignal, suggestion.Kind);
        Assert.Equal(9, suggestion.TopicId);
        Assert.Equal(3, suggestion.SignalId);
        Assert.Equal(0.62, suggestion.Confidence);
        Assert.Equal("assign:3:9", suggestion.DedupKey);
        Assert.Equal(SuggestionStatus.Pending, suggestion.Status);
        Assert.Equal("{}", suggestion.PayloadJson);
        Assert.Equal(Now, suggestion.CreatedUtc);
        Assert.Equal("Model przewiduje ten temat z pewnością 62% (automatycznie od 85%). Druga możliwość: 21%.", suggestion.Evidence);
    }

    [Fact]
    public void Custom_thresholds_are_used()
    {
        var settings = new TrackerSettings { ModelAutoThreshold = 0.6, ModelSuggestThreshold = 0.3 };

        Assert.Equal(Disposition.Topic, Unscoped(Run([Rdp(1)], classifier: new FakeClassifier(9, 0.65), settings: settings), 1).Disposition);
        Assert.Single(Run([Rdp(1)], classifier: new FakeClassifier(9, 0.35), settings: settings).Suggestions);
    }

    [Fact]
    public void Model_gets_features_with_context_tokens()
    {
        var classifier = new FakeClassifier(9, 0.9);
        Run([Rdp(1)], classifier: classifier, context: new Dictionary<long, IReadOnlyList<string>> { [1] = ["vpn:acme-vpn"] });

        var features = Assert.Single(classifier.Seen);
        Assert.Equal(["vpn:acme-vpn"], features.ContextTokens);
        Assert.Contains("host:srv-acme-01", features.Tokens);
    }

    [Fact]
    public void Not_ready_or_missing_classifier_is_skipped()
    {
        var notReady = new FakeClassifier(9, 0.99) { Ready = false };

        Assert.Equal(Disposition.Unassigned, Unscoped(Run([Rdp(1)], classifier: notReady), 1).Disposition);
        Assert.Equal(0, notReady.Calls);
        Assert.Equal(Disposition.Unassigned, Unscoped(Run([Rdp(1)]), 1).Disposition);
        Assert.Equal(Disposition.Unassigned, Unscoped(Run([Rdp(1)], classifier: new FakeClassifier(null, 0)), 1).Disposition);
    }

    [Fact]
    public void Rule_wins_over_model()
    {
        var classifier = new FakeClassifier(9, 0.99);

        Assert.Equal(7, Unscoped(Run([Rdp(1)], rules: [AssignRule(1, 7, "srv")], classifier: classifier), 1).TopicId);
        Assert.Equal(0, classifier.Calls);
    }

    [Fact]
    public void Placeholders()
    {
        var expired = FeaturizerTests.Stored(1, SignalSource.Window, "", "(wygasłe)", PrivacyClass.Unknown) with { Identity = SignalKey.ExpiredPlaceholder(SignalSource.Window) };
        var hidden = FeaturizerTests.Stored(2, SignalSource.Window, "", "(prywatne)", PrivacyClass.Private) with { Identity = SignalKey.PrivatePlaceholder(SignalSource.Window) };
        var catchAll = new Rule { Id = 1, Action = RuleAction.AssignTopic, TopicId = 7, Field = RuleField.Any, Match = MatchType.Glob, Pattern = "*" };

        var output = Run([expired, hidden], [L(1, 1, 5)], [catchAll]);

        Assert.Equal(Disposition.Unassigned, Unscoped(output, 1).Disposition);
        Assert.Equal(Disposition.Private, Unscoped(output, 2).Disposition);
    }

    [Fact]
    public void One_unscoped_row_per_signal_and_labels_of_unknown_signals_are_ignored()
    {
        var signals = Enumerable.Range(1, 20).Select(i => Rdp(i, i % 3 == 0 ? PrivacyClass.Unknown : PrivacyClass.Business)).ToList();

        var output = Run(signals, [L(1, 999, 5), L(2, 4, 6)], [AssignRule(1, 7, "srv-acme-1")], new FakeClassifier(9, 0.7));

        Assert.Equal(20, output.Assignments.Count);
        Assert.Equal(signals.Select(s => s.Id), output.Assignments.Select(a => a.SignalId));
        Assert.DoesNotContain(output.Assignments, a => a.SignalId == 999);
        Assert.Equal(output.Suggestions.Count, output.Suggestions.Select(s => s.DedupKey).Distinct().Count());
    }

    [Fact]
    public void Dedup_key_format()
    {
        Assert.Equal("assign:12345:67", ClassificationPipeline.AssignDedupKey(12345, 67));
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private sealed class FakeClassifier(long? topicId, double confidence, (long TopicId, double Score)? runnerUp = null) : ITopicClassifier
    {
        public bool Ready { get; init; } = true;

        public int Calls { get; private set; }

        public List<SignalFeatures> Seen { get; } = [];

        public bool IsReady => Ready;

        public ModelInfo? Info => null;

        public TrainingReport Train(IReadOnlyList<TrainingExample> examples, TrackerSettings settings) => throw new NotSupportedException();

        public TopicPrediction? Predict(SignalFeatures features)
        {
            Calls++;
            Seen.Add(features);
            if (topicId is null)
            {
                return null;
            }

            List<ScoredTopic> top = [new(topicId.Value, confidence)];
            if (runnerUp is { } second)
            {
                top.Add(new ScoredTopic(second.TopicId, second.Score));
            }

            return new TopicPrediction(topicId.Value, confidence, top);
        }
    }
}

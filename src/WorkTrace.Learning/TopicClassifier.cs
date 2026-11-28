using System.Collections.Frozen;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.ML;
using Microsoft.ML.Data;
using Microsoft.ML.Trainers;
using Microsoft.ML.Transforms.Text;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Learning;

internal enum TrainerKind
{
    SdcaMaximumEntropy,
    LbfgsMaximumEntropy,
    OneVersusAllLogistic,
}

/// <summary>
/// Featurization and trainer choice. The defaults are what <c>ClassifierBenchmarkTests</c> selected on the
/// synthetic clients: L-BFGS maximum entropy matched SDCA's accuracy, trained faster, and unlike SDCA with its
/// automatic regularization never put a wrong answer above the auto-assign threshold. Unnormalized n-gram counts
/// with L2 = 0.1 gave confident right answers; L2-normalized vectors left almost every prediction under 0.85.
/// </summary>
internal sealed record ClassifierTuning
{
    public static ClassifierTuning Default { get; } = new();

    public TrainerKind Trainer { get; init; } = TrainerKind.LbfgsMaximumEntropy;
    /// <summary>Word n-grams up to this length (all lengths from 1).</summary>
    public int WordNgramLength { get; init; } = 2;
    /// <summary>Character n-grams of exactly this length; 0 disables them.</summary>
    public int CharNgramLength { get; init; } = 3;
    /// <summary>Folds of the cross-validation; it runs only with at least <see cref="CrossValidationMinExamples"/> examples.</summary>
    public int CrossValidationFolds { get; init; } = 5;
    public int CrossValidationMinExamples { get; init; } = 50;
    public int TopCandidates { get; init; } = 3;
    /// <summary>L2 regularization of the trainer; null keeps the ML.NET default.</summary>
    public float? L2 { get; init; } = 0.1f;
    public TextFeaturizingEstimator.NormFunction Norm { get; init; } = TextFeaturizingEstimator.NormFunction.None;
    /// <summary>Leave src:/proc:/ext:/app: tokens out of the model text (they describe the activity, not the client).</summary>
    public bool DropGenericTokens { get; init; } = true;
    /// <summary>Scale example weights so every topic has the same effective example count (counters majority-class bias).</summary>
    public bool BalanceTopics { get; init; } = true;
}

/// <summary>
/// ML.NET multiclass classifier: word and character n-grams of the feature tokens and context tokens, a
/// maximum-entropy trainer with example weights, a fixed seed and single-threaded training (deterministic).
/// The model and its metadata live in one file in the model directory, replaced atomically.
/// Input without a single informative token known from training gets no prediction (out-of-vocabulary guard).
/// </summary>
public sealed class TopicClassifier : ITopicClassifier
{
    internal const string ModelFileName = "topic-model.wtm";
    private const int Seed = 20260101;
    private const int FormatVersion = 1;
    private const string MetaEntry = "meta.json";
    private const string ModelEntry = "model.zip";

    private readonly string _directory;
    private readonly ClassifierTuning _tuning;
    private readonly object _trainGate = new();
    private volatile ModelState? _state;

    public TopicClassifier(LearningOptions options)
        : this(options, ClassifierTuning.Default)
    {
    }

    internal TopicClassifier(LearningOptions options, ClassifierTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(options);
        _directory = options.ModelDirectory;
        _tuning = tuning;
        _state = TryLoad(Path.Combine(_directory, ModelFileName));
    }

    public bool IsReady => _state is not null;

    public ModelInfo? Info => _state?.Info;

    internal string ModelPath => Path.Combine(_directory, ModelFileName);

    public TrainingReport Train(IReadOnlyList<TrainingExample> examples, TrackerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(examples);
        ArgumentNullException.ThrowIfNull(settings);

        lock (_trainGate)
        {
            var usable = examples.Where(e => e.Weight > 0 && float.IsFinite(e.Weight)).ToList();
            var minPerTopic = Math.Max(1, settings.ModelMinExamplesPerTopic);
            var perTopic = usable.GroupBy(e => e.TopicId).ToDictionary(g => g.Key, g => g.Count());
            if (perTopic.Count < 2)
            {
                return Skipped(string.Create(CultureInfo.InvariantCulture,
                    $"Za mało tematów do nauki modelu: {perTopic.Count} (potrzebne co najmniej 2)."));
            }

            var qualifying = perTopic.Where(p => p.Value >= minPerTopic).Select(p => p.Key).ToHashSet();
            if (qualifying.Count < 2)
            {
                return Skipped(string.Create(CultureInfo.InvariantCulture,
                    $"Za mało przykładów: tylko {qualifying.Count} z {perTopic.Count} tematów ma co najmniej {minPerTopic} przykładów (potrzebne 2 takie tematy)."));
            }

            var trainSet = usable.Where(e => qualifying.Contains(e.TopicId)).ToList();
            // Balancing scales by example count (not weight sum) so a heavy example does not shrink its topic's others.
            var meanCount = (double)trainSet.Count / qualifying.Count;
            var rows = trainSet.Select(e => new InputRow
            {
                Text = TextOf(e.Features, _tuning.DropGenericTokens),
                Label = e.TopicId.ToString(CultureInfo.InvariantCulture),
                Weight = _tuning.BalanceTopics ? (float)(e.Weight * meanCount / perTopic[e.TopicId]) : e.Weight,
            }).ToList();

            var ml = new MLContext(seed: Seed);
            var data = ml.Data.LoadFromEnumerable(rows);
            var pipeline = BuildPipeline(ml);

            double? accuracy = null;
            if (rows.Count >= _tuning.CrossValidationMinExamples)
            {
                var folds = ml.MulticlassClassification.CrossValidate(
                    data, pipeline, numberOfFolds: _tuning.CrossValidationFolds, labelColumnName: "Label", seed: Seed);
                accuracy = folds.Average(f => f.Metrics.MicroAccuracy);
            }

            var model = pipeline.Fit(data);
            var info = new ModelInfo(DateTimeOffset.UtcNow, trainSet.Count, qualifying.Count, accuracy);
            var meta = new ModelMeta
            {
                FormatVersion = FormatVersion,
                Info = info,
                DropGenericTokens = _tuning.DropGenericTokens,
                InformativeTokens = InformativeTokens(trainSet).Order(StringComparer.Ordinal).ToArray(),
            };

            Persist(ml, model, data.Schema, meta);
            _state = ModelState.Create(ml, model, meta, _tuning.TopCandidates);
            return new TrainingReport(true, null, info);
        }
    }

    public TopicPrediction? Predict(SignalFeatures features)
    {
        ArgumentNullException.ThrowIfNull(features);
        var state = _state;
        if (state is null)
        {
            return null;
        }

        // Out-of-vocabulary guard: no informative overlap with training means the model knows nothing about it.
        if (!features.Tokens.Any(state.Informative.Contains) && !features.ContextTokens.Any(state.Informative.Contains))
        {
            return null;
        }

        return state.Predict(TextOf(features, state.DropGenericTokens));
    }

    /// <summary>The raw model output without the out-of-vocabulary guard (tests only).</summary>
    internal TopicPrediction? PredictUnguarded(SignalFeatures features) =>
        _state is { } state ? state.Predict(TextOf(features, state.DropGenericTokens)) : null;

    /// <summary>The text the featurizer sees: tokens, then context tokens, space separated.</summary>
    internal static string TextOf(SignalFeatures features, bool dropGeneric) =>
        string.Join(' ', features.Tokens.Concat(features.ContextTokens)
            .Where(t => t.Length > 0 && !(dropGeneric && TokenKinds.HasGenericPrefix(t))));

    /// <summary>
    /// Tokens that may carry evidence about the topic: not generic (src:/proc:/ext:/app: prefixed, process, app or
    /// extension names, numbers) and present in examples of at most half of the topics (at least one).
    /// </summary>
    internal static HashSet<string> InformativeTokens(IReadOnlyList<TrainingExample> examples)
    {
        var generic = TokenKinds.GenericWords(examples.Select(e => e.Features));
        var topicsPerToken = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
        foreach (var example in examples)
        {
            foreach (var token in example.Features.Tokens.Concat(example.Features.ContextTokens))
            {
                if (token.Length < 2 || TokenKinds.HasGenericPrefix(token) || TokenKinds.IsNumeric(token) || generic.Contains(token))
                {
                    continue;
                }

                if (!topicsPerToken.TryGetValue(token, out var topics))
                {
                    topicsPerToken[token] = topics = [];
                }

                topics.Add(example.TopicId);
            }
        }

        var topicCount = examples.Select(e => e.TopicId).Distinct().Count();
        var limit = Math.Max(1, topicCount / 2);
        return topicsPerToken.Where(p => p.Value.Count <= limit).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
    }

    private TrainingReport Skipped(string reason) => new(false, reason, _state?.Info);

    private IEstimator<ITransformer> BuildPipeline(MLContext ml)
    {
        var textOptions = new TextFeaturizingEstimator.Options
        {
            CaseMode = TextNormalizingEstimator.CaseMode.Lower,
            KeepDiacritics = true,
            KeepPunctuations = true,
            KeepNumbers = true,
            StopWordsRemoverOptions = null,
            WordFeatureExtractor = new WordBagEstimator.Options { NgramLength = _tuning.WordNgramLength, UseAllLengths = true },
            CharFeatureExtractor = _tuning.CharNgramLength > 0
                ? new WordBagEstimator.Options { NgramLength = _tuning.CharNgramLength, UseAllLengths = false }
                : null,
            Norm = _tuning.Norm,
        };

        var featurize = ml.Transforms.Conversion.MapValueToKey("Label")
            .Append(ml.Transforms.Text.FeaturizeText("Features", textOptions, nameof(InputRow.Text)));

        IEstimator<ITransformer> trainer = _tuning.Trainer switch
        {
            TrainerKind.SdcaMaximumEntropy => ml.MulticlassClassification.Trainers.SdcaMaximumEntropy(
                new SdcaMaximumEntropyMulticlassTrainer.Options
                {
                    LabelColumnName = "Label",
                    FeatureColumnName = "Features",
                    ExampleWeightColumnName = nameof(InputRow.Weight),
                    NumberOfThreads = 1,
                    L2Regularization = _tuning.L2,
                }),
            TrainerKind.LbfgsMaximumEntropy => ml.MulticlassClassification.Trainers.LbfgsMaximumEntropy(
                new LbfgsMaximumEntropyMulticlassTrainer.Options
                {
                    LabelColumnName = "Label",
                    FeatureColumnName = "Features",
                    ExampleWeightColumnName = nameof(InputRow.Weight),
                    NumberOfThreads = 1,
                    L2Regularization = _tuning.L2 ?? 1f,
                }),
            TrainerKind.OneVersusAllLogistic => ml.MulticlassClassification.Trainers.OneVersusAll(
                ml.BinaryClassification.Trainers.LbfgsLogisticRegression(
                    new LbfgsLogisticRegressionBinaryTrainer.Options
                    {
                        LabelColumnName = "Label",
                        FeatureColumnName = "Features",
                        ExampleWeightColumnName = nameof(InputRow.Weight),
                        NumberOfThreads = 1,
                        L2Regularization = _tuning.L2 ?? 1f,
                    }),
                labelColumnName: "Label",
                useProbabilities: true),
            _ => throw new InvalidOperationException("Unknown trainer."),
        };

        return featurize.Append(trainer);
    }

    private void Persist(MLContext ml, ITransformer model, DataViewSchema schema, ModelMeta meta)
    {
        Directory.CreateDirectory(_directory);
        var final = ModelPath;
        var temp = final + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                using (var metaStream = archive.CreateEntry(MetaEntry, CompressionLevel.Optimal).Open())
                {
                    JsonSerializer.Serialize(metaStream, meta);
                }

                using var modelBuffer = new MemoryStream();
                ml.Model.Save(model, schema, modelBuffer);
                using var modelStream = archive.CreateEntry(ModelEntry, CompressionLevel.NoCompression).Open();
                modelBuffer.Position = 0;
                modelBuffer.CopyTo(modelStream);
            }

            // Same-volume rename with replace: readers see either the old or the new file, never a partial one.
            File.Move(temp, final, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private ModelState? TryLoad(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read);
            ModelMeta? meta;
            using (var metaStream = archive.GetEntry(MetaEntry)?.Open() ?? throw new InvalidDataException())
            {
                meta = JsonSerializer.Deserialize<ModelMeta>(metaStream);
            }

            if (meta is null || meta.FormatVersion != FormatVersion)
            {
                return null;
            }

            using var modelBuffer = new MemoryStream();
            using (var modelStream = archive.GetEntry(ModelEntry)?.Open() ?? throw new InvalidDataException())
            {
                modelStream.CopyTo(modelBuffer);
            }

            modelBuffer.Position = 0;
            var ml = new MLContext(seed: Seed);
            var model = ml.Model.Load(modelBuffer, out _);
            return ModelState.Create(ml, model, meta, _tuning.TopCandidates);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or InvalidOperationException or FormatException or UnauthorizedAccessException)
        {
            // A damaged or foreign file: start without a model; the next training replaces it.
            return null;
        }
    }

    private sealed class InputRow
    {
        public string Text { get; set; } = "";
        public string Label { get; set; } = "";
        public float Weight { get; set; } = 1f;
    }

    private sealed class OutputRow
    {
        public float[] Score { get; set; } = [];
    }

    private sealed class ModelMeta
    {
        public int FormatVersion { get; set; }
        public ModelInfo Info { get; set; } = new(default, 0, 0, null);
        public bool DropGenericTokens { get; set; }
        public string[] InformativeTokens { get; set; } = [];
    }

    private sealed class ModelState
    {
        private readonly object _gate = new();
        private readonly PredictionEngine<InputRow, OutputRow> _engine;
        private readonly long[] _slotTopics;
        private readonly int _top;

        private ModelState(PredictionEngine<InputRow, OutputRow> engine, long[] slotTopics, ModelMeta meta, int top)
        {
            _engine = engine;
            _slotTopics = slotTopics;
            _top = top;
            Info = meta.Info;
            DropGenericTokens = meta.DropGenericTokens;
            Informative = meta.InformativeTokens.ToFrozenSet(StringComparer.Ordinal);
        }

        public ModelInfo Info { get; }

        public bool DropGenericTokens { get; }

        public FrozenSet<string> Informative { get; }

        public static ModelState Create(MLContext ml, ITransformer model, ModelMeta meta, int top)
        {
            var engine = ml.Model.CreatePredictionEngine<InputRow, OutputRow>(model);
            VBuffer<ReadOnlyMemory<char>> names = default;
            engine.OutputSchema["Score"].GetSlotNames(ref names);
            var slots = names.DenseValues()
                .Select(n => long.Parse(n.Span, NumberStyles.Integer, CultureInfo.InvariantCulture))
                .ToArray();
            return new ModelState(engine, slots, meta, top);
        }

        public TopicPrediction? Predict(string text)
        {
            float[] scores;
            lock (_gate)
            {
                scores = _engine.Predict(new InputRow { Text = text }).Score;
            }

            if (scores.Length == 0 || scores.Length != _slotTopics.Length)
            {
                return null;
            }

            var sum = scores.Where(float.IsFinite).Sum(s => Math.Max(0, (double)s));
            if (sum <= 0)
            {
                return null;
            }

            var ranked = scores
                .Select((s, i) => new ScoredTopic(_slotTopics[i], float.IsFinite(s) ? Math.Max(0, s) / sum : 0))
                .OrderByDescending(s => s.Score)
                .ThenBy(s => s.TopicId)
                .Take(Math.Max(1, _top))
                .ToList();
            return new TopicPrediction(ranked[0].TopicId, ranked[0].Score, ranked);
        }
    }
}

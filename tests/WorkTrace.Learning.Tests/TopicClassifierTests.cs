using System.Diagnostics;
using WorkTrace.Core.Model;
using Xunit.Abstractions;

namespace WorkTrace.Learning.Tests;

/// <summary>One model trained on 30 examples per invented client, shared by the read-only tests.</summary>
public sealed class TrainedModelFixture : IDisposable
{
    private readonly TempDir _dir = new();

    public TrainedModelFixture()
    {
        Train = Synth.Examples(30, seed: 11);
        Test = Synth.Examples(100, seed: 99);
        Classifier = new TopicClassifier(new LearningOptions { ModelDirectory = _dir.Path });
        var sw = Stopwatch.StartNew();
        Report = Classifier.Train(Train, new TrackerSettings());
        TrainingTime = sw.Elapsed;
    }

    public string Directory => _dir.Path;
    public List<TrainingExample> Train { get; }
    public List<TrainingExample> Test { get; }
    public TopicClassifier Classifier { get; }
    public TrainingReport Report { get; }
    public TimeSpan TrainingTime { get; }

    public void Dispose() => _dir.Dispose();
}

public sealed class TopicClassifierTests(TrainedModelFixture model, ITestOutputHelper output) : IClassFixture<TrainedModelFixture>
{
    private static readonly TrackerSettings Settings = new();

    [Fact]
    public void HeldOutAccuracy_IsAtLeast90Percent_AndNoWrongAutoAssignment()
    {
        Assert.True(model.Report.Trained, model.Report.SkippedReason);

        var sw = Stopwatch.StartNew();
        var predictions = model.Test.Select(e => (Example: e, Prediction: model.Classifier.Predict(e.Features))).ToList();
        var perPrediction = sw.Elapsed / model.Test.Count;

        var accuracy = predictions.Count(p => p.Prediction?.TopicId == p.Example.TopicId) / (double)predictions.Count;
        var wrongAuto = predictions.Count(p => p.Prediction is { } pr && pr.TopicId != p.Example.TopicId && pr.Confidence >= Settings.ModelAutoThreshold);
        output.WriteLine($"train {model.Train.Count} examples in {model.TrainingTime.TotalMilliseconds:F0} ms (incl. 5-fold CV), " +
                         $"predict {perPrediction.TotalMicroseconds:F0} us, held-out accuracy {accuracy:F3} on {model.Test.Count}, " +
                         $"CV accuracy {model.Report.Info?.CrossValidatedAccuracy:F3}, wrong auto {wrongAuto}");

        Assert.True(accuracy >= 0.9, $"accuracy {accuracy:F3}");
        Assert.Equal(0, wrongAuto);
    }

    [Fact]
    public void Info_DescribesTheModel_WithCrossValidatedAccuracy()
    {
        var info = model.Classifier.Info;
        Assert.NotNull(info);
        Assert.Equal(90, info.Examples);
        Assert.Equal(3, info.Topics);
        Assert.NotNull(info.CrossValidatedAccuracy);
        Assert.InRange(info.CrossValidatedAccuracy.Value, 0.85, 1.0);
    }

    [Fact]
    public void Predict_ReturnsSortedProbabilities_WinnerFirst()
    {
        var prediction = model.Classifier.Predict(Synth.Features(SignalSource.Rdp, "mstsc", "srv-globex-db42 - Podłączanie pulpitu zdalnego",
            Synth.Attrs((AttrKeys.Host, "srv-globex-db42"))));

        Assert.NotNull(prediction);
        Assert.Equal(Synth.Globex.TopicId, prediction.TopicId);
        Assert.True(prediction.Confidence >= Settings.ModelAutoThreshold, $"confidence {prediction.Confidence:F2}");
        Assert.Equal(3, prediction.Top.Count);
        Assert.Equal(prediction.TopicId, prediction.Top[0].TopicId);
        Assert.Equal(prediction.Confidence, prediction.Top[0].Score);
        Assert.True(prediction.Top.Zip(prediction.Top.Skip(1)).All(p => p.First.Score >= p.Second.Score));
        Assert.InRange(prediction.Top.Sum(t => t.Score), 0.999, 1.001);
    }

    [Fact]
    public void Persistence_NewInstanceLoadsTheModel_AndPredictsTheSame()
    {
        var reloaded = new TopicClassifier(new LearningOptions { ModelDirectory = model.Directory });

        Assert.True(reloaded.IsReady);
        Assert.Equal(model.Classifier.Info, reloaded.Info);
        foreach (var e in model.Test.Take(60))
        {
            var a = model.Classifier.Predict(e.Features);
            var b = reloaded.Predict(e.Features);
            Assert.Equal(a?.TopicId, b?.TopicId);
            Assert.Equal(a?.Top.Select(t => (t.TopicId, t.Score)), b?.Top.Select(t => (t.TopicId, t.Score)));
        }

        Assert.Single(Directory.GetFiles(model.Directory));
    }

    [Fact]
    public void Training_IsDeterministic()
    {
        using var dir = new TempDir();
        var second = new TopicClassifier(new LearningOptions { ModelDirectory = dir.Path });
        var report = second.Train(model.Train, Settings);

        Assert.Equal(model.Report.Info?.CrossValidatedAccuracy, report.Info?.CrossValidatedAccuracy);
        foreach (var e in model.Test.Take(60))
        {
            Assert.Equal(
                model.Classifier.Predict(e.Features)?.Top.Select(t => (t.TopicId, t.Score)),
                second.Predict(e.Features)?.Top.Select(t => (t.TopicId, t.Score)));
        }
    }

    [Fact]
    public void Predict_IsThreadSafe()
    {
        var inputs = model.Test.Take(200).Select(e => e.Features).ToArray();
        var expected = inputs.Select(f => model.Classifier.Predict(f)?.Confidence).ToArray();
        var actual = new double?[inputs.Length];

        Parallel.For(0, inputs.Length * 4, new ParallelOptions { MaxDegreeOfParallelism = 8 },
            i => actual[i % inputs.Length] = model.Classifier.Predict(inputs[i % inputs.Length])?.Confidence);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NoModel_PredictReturnsNull()
    {
        using var dir = new TempDir();
        var classifier = new TopicClassifier(new LearningOptions { ModelDirectory = dir.Path });

        Assert.False(classifier.IsReady);
        Assert.Null(classifier.Info);
        Assert.Null(classifier.Predict(model.Test[0].Features));
    }

    [Fact]
    public void DamagedModelFile_StartsWithoutModel_AndTrainingReplacesIt()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, TopicClassifier.ModelFileName), "not a model");

        var classifier = new TopicClassifier(new LearningOptions { ModelDirectory = dir.Path });
        Assert.False(classifier.IsReady);

        var report = classifier.Train(Synth.Examples(6, seed: 3), Settings);
        Assert.True(report.Trained);
        Assert.True(new TopicClassifier(new LearningOptions { ModelDirectory = dir.Path }).IsReady);
    }
}

/// <summary>Tests that train their own small models.</summary>
public sealed class TopicClassifierTrainingTests(ITestOutputHelper output)
{
    private static readonly TrackerSettings Settings = new();

    [Fact]
    public void OutOfVocabularyGuard_ImbalancedTraining_DoesNotAssignUnrelatedWorkToTheBigClient()
    {
        var examples = Synth.Examples(90, seed: 5, Synth.Acme).Concat(Synth.Examples(10, seed: 6, Synth.Globex)).ToList();
        using var dir = new TempDir();
        var classifier = new TopicClassifier(new LearningOptions { ModelDirectory = dir.Path });
        Assert.True(classifier.Train(examples, Settings).Trained);

        // Shares only generic tokens (src:, proc:, ext: and the extension word) with the training data.
        var unrelated = new[]
        {
            Synth.Features(SignalSource.Window, "notepad", "przepis na pierogi.txt", Synth.Attrs((AttrKeys.Ext, "txt"))),
            Synth.Features(SignalSource.Rdp, "mstsc", "zdalny", Synth.Attrs((AttrKeys.Host, "10.9.8.7"))),
            Synth.Features(SignalSource.OfficeDoc, "excel", "budżet domowy.xlsx",
                Synth.Attrs((AttrKeys.Path, @"E:\Prywatne\budżet domowy.xlsx"), (AttrKeys.Ext, "xlsx"))),
        };

        foreach (var f in unrelated)
        {
            var raw = classifier.PredictUnguarded(f);
            output.WriteLine($"unguarded: {raw?.TopicId} {raw?.Confidence:F2}");
            var guarded = classifier.Predict(f);
            Assert.True(guarded is null || guarded.Confidence < Settings.ModelSuggestThreshold,
                $"unrelated input predicted {guarded?.TopicId} at {guarded?.Confidence:F2}");
        }

        // The minority client is still recognised, also from a context token alone.
        var globexHost = classifier.Predict(Synth.Features(SignalSource.Rdp, "mstsc", "srv-globex-web77 - Podłączanie pulpitu zdalnego",
            Synth.Attrs((AttrKeys.Host, "srv-globex-web77"))));
        Assert.Equal(Synth.Globex.TopicId, globexHost?.TopicId);

        var vpnOnly = classifier.Predict(Synth.Features(SignalSource.Window, "notepad", "x", null, "vpn:globex-vpn"));
        Assert.Equal(Synth.Globex.TopicId, vpnOnly?.TopicId);
    }

    [Fact]
    public void Skip_FewerThanTwoTopics()
    {
        using var dir = new TempDir();
        var classifier = new TopicClassifier(new LearningOptions { ModelDirectory = dir.Path });

        var report = classifier.Train(Synth.Examples(20, seed: 1, Synth.Acme), Settings);

        Assert.False(report.Trained);
        Assert.Contains("tematów", report.SkippedReason);
        Assert.Null(report.Info);
        Assert.False(classifier.IsReady);
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void Skip_TooFewExamplesPerTopic()
    {
        using var dir = new TempDir();
        var classifier = new TopicClassifier(new LearningOptions { ModelDirectory = dir.Path });
        var examples = Synth.Examples(5, seed: 1, Synth.Acme).Concat(Synth.Examples(4, seed: 2, Synth.Globex)).ToList();

        var report = classifier.Train(examples, Settings with { ModelMinExamplesPerTopic = 5 });

        Assert.False(report.Trained);
        Assert.Contains("przykładów", report.SkippedReason);
        Assert.False(classifier.IsReady);
    }

    [Fact]
    public void Skip_KeepsTheCurrentModel()
    {
        using var dir = new TempDir();
        var classifier = new TopicClassifier(new LearningOptions { ModelDirectory = dir.Path });
        var first = classifier.Train(Synth.Examples(6, seed: 1), Settings);
        Assert.True(first.Trained);
        var bytes = File.ReadAllBytes(Path.Combine(dir.Path, TopicClassifier.ModelFileName));

        var skipped = classifier.Train(Synth.Examples(6, seed: 1, Synth.Acme), Settings);

        Assert.False(skipped.Trained);
        Assert.NotNull(skipped.SkippedReason);
        Assert.Equal(first.Info, skipped.Info);
        Assert.True(classifier.IsReady);
        Assert.Equal(first.Info, classifier.Info);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(dir.Path, TopicClassifier.ModelFileName)));
    }

    [Fact]
    public void TopicsBelowTheMinimum_AreLeftOut_WhenTwoOthersQualify()
    {
        using var dir = new TempDir();
        var classifier = new TopicClassifier(new LearningOptions { ModelDirectory = dir.Path });
        var examples = Synth.Examples(8, seed: 1, Synth.Acme, Synth.Globex).Concat(Synth.Examples(2, seed: 2, Synth.Initech)).ToList();

        var report = classifier.Train(examples, Settings);

        Assert.True(report.Trained);
        Assert.Equal(2, report.Info?.Topics);
        Assert.Equal(16, report.Info?.Examples);
        Assert.Null(report.Info?.CrossValidatedAccuracy); // 16 examples: not enough for cross-validation
        var p = classifier.Predict(Synth.Features(SignalSource.BrowserTab, "chrome", "Panel", Synth.Attrs((AttrKeys.Domain, "acme.example"))));
        Assert.DoesNotContain(p!.Top, t => t.TopicId == Synth.Initech.TopicId);
    }

    [Fact]
    public void ExampleWeights_AreHonoured()
    {
        // The same word "wspolny" labelled for both topics; only the weights of those two examples differ.
        double ProbabilityOfTopic1(float weight1, float weight2)
        {
            var examples = new List<TrainingExample>();
            for (var i = 0; i < 5; i++)
            {
                examples.Add(new(Synth.Features(SignalSource.Window, "app", $"alfa a{i}x"), 1));
                examples.Add(new(Synth.Features(SignalSource.Window, "app", $"beta b{i}y"), 2));
            }

            examples.Add(new(Synth.Features(SignalSource.Window, "app", "wspolny"), 1, weight1));
            examples.Add(new(Synth.Features(SignalSource.Window, "app", "wspolny"), 2, weight2));

            using var dir = new TempDir();
            var classifier = new TopicClassifier(new LearningOptions { ModelDirectory = dir.Path });
            Assert.True(classifier.Train(examples, Settings).Trained);

            var probe = Synth.Features(SignalSource.Window, "app", "wspolny");

            // A word labelled for every topic is not informative: the public Predict declines to answer.
            Assert.Null(classifier.Predict(probe));

            return classifier.PredictUnguarded(probe)!.Top.Single(t => t.TopicId == 1).Score;
        }

        var favoursTopic1 = ProbabilityOfTopic1(5f, 0.2f);
        var favoursTopic2 = ProbabilityOfTopic1(0.2f, 5f);
        output.WriteLine($"P(topic 1 | wspolny): {favoursTopic1:F2} vs {favoursTopic2:F2}");
        Assert.True(favoursTopic1 > 0.75, $"{favoursTopic1:F2}");
        Assert.True(favoursTopic2 < 0.25, $"{favoursTopic2:F2}");
    }
}

using System.Diagnostics;
using Microsoft.ML.Transforms.Text;
using WorkTrace.Core.Model;
using Xunit.Abstractions;

namespace WorkTrace.Learning.Tests;

/// <summary>
/// Trainer / featurization comparison used to choose <see cref="ClassifierTuning.Default"/>. Takes about 30 s, so
/// it only runs when the environment variable WORKTRACE_BENCHMARK is set to 1:
/// <c>WORKTRACE_BENCHMARK=1 dotnet test --filter Category=Benchmark --logger "console;verbosity=detailed"</c>.
/// </summary>
[Trait("Category", "Benchmark")]
public sealed class ClassifierBenchmarkTests(ITestOutputHelper output)
{
    [Fact]
    public void CompareTrainers()
    {
        if (Environment.GetEnvironmentVariable("WORKTRACE_BENCHMARK") != "1")
        {
            output.WriteLine("Skipped: set WORKTRACE_BENCHMARK=1 to run the benchmark.");
            return;
        }

        var test = Synth.Examples(100, seed: 99);
        var settings = new TrackerSettings();
        var none = TextFeaturizingEstimator.NormFunction.None;
        var configs = new List<ClassifierTuning> { ClassifierTuning.Default };
        foreach (var (drop, balance) in new[] { (false, false), (true, false), (true, true) })
        {
            configs.Add(new() { Trainer = TrainerKind.SdcaMaximumEntropy, DropGenericTokens = drop, BalanceTopics = balance });
            configs.Add(new() { Trainer = TrainerKind.SdcaMaximumEntropy, L2 = 0.001f, DropGenericTokens = drop, BalanceTopics = balance });
            configs.Add(new() { Trainer = TrainerKind.LbfgsMaximumEntropy, L2 = 0.01f, DropGenericTokens = drop, BalanceTopics = balance });
            configs.Add(new() { Trainer = TrainerKind.LbfgsMaximumEntropy, L2 = 0.01f, Norm = none, DropGenericTokens = drop, BalanceTopics = balance });
            configs.Add(new() { Trainer = TrainerKind.LbfgsMaximumEntropy, L2 = 0.1f, Norm = none, DropGenericTokens = drop, BalanceTopics = balance });
            configs.Add(new() { Trainer = TrainerKind.LbfgsMaximumEntropy, L2 = 0.1f, Norm = none, CharNgramLength = 0, DropGenericTokens = drop, BalanceTopics = balance });
            configs.Add(new() { Trainer = TrainerKind.LbfgsMaximumEntropy, L2 = 0.1f, Norm = none, WordNgramLength = 2, DropGenericTokens = drop, BalanceTopics = balance });
            configs.Add(new() { Trainer = TrainerKind.OneVersusAllLogistic, L2 = 0.1f, Norm = none, DropGenericTokens = drop, BalanceTopics = balance });
        }

        foreach (var perClient in new[] { 12, 30 })
        {
            var train = Synth.Examples(perClient, seed: 11);
            foreach (var tuning0 in configs)
            {
                var tuning = tuning0 with { CrossValidationMinExamples = int.MaxValue };
                using var dir = new TempDir();
                var classifier = new TopicClassifier(new LearningOptions { ModelDirectory = dir.Path }, tuning);
                var sw = Stopwatch.StartNew();
                classifier.Train(train, settings);
                var trainMs = sw.ElapsedMilliseconds;

                sw.Restart();
                int correct = 0, auto = 0, autoWrong = 0, suggestWrong = 0;
                double confCorrect = 0, confWrong = 0;
                foreach (var e in test)
                {
                    var p = classifier.Predict(e.Features);
                    var ok = p?.TopicId == e.TopicId;
                    correct += ok ? 1 : 0;
                    if (p is not null)
                    {
                        if (ok) { confCorrect += p.Confidence; } else { confWrong += p.Confidence; }
                        if (p.Confidence >= settings.ModelAutoThreshold)
                        {
                            auto++;
                            autoWrong += ok ? 0 : 1;
                        }
                        else if (!ok && p.Confidence >= settings.ModelSuggestThreshold)
                        {
                            suggestWrong++;
                        }
                    }
                }

                var perPredictUs = sw.Elapsed.TotalMicroseconds / test.Count;
                var wrong = test.Count - correct;
                output.WriteLine(
                    $"n={perClient} {tuning.Trainer,-20} w={tuning.WordNgramLength} c={tuning.CharNgramLength} l2={tuning.L2} norm={tuning.Norm} drop={tuning.DropGenericTokens} bal={tuning.BalanceTopics}: " +
                    $"acc={(double)correct / test.Count:F3} train={trainMs}ms predict={perPredictUs:F0}us auto={auto} autoWrong={autoWrong} " +
                    $"suggestWrong={suggestWrong} confOk={confCorrect / Math.Max(1, correct):F2} confWrong={confWrong / Math.Max(1, wrong):F2}");
            }
        }
    }
}

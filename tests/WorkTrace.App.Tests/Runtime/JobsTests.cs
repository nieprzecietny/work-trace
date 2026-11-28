using Microsoft.Extensions.DependencyInjection;
using WorkTrace.App.Runtime;
using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests.Runtime;

public sealed class JobsTests
{
    private static NormalizedSignal Rdp(string host) => new()
    {
        Identity = new SignalKey(SignalSource.Rdp, "mstsc", host),
        DisplayName = $"{host} (pulpit zdalny)",
        Privacy = PrivacyClass.Business,
        Attributes = new Dictionary<string, string> { [AttrKeys.Host] = host },
        WindowHandle = 1,
    };

    private static async Task StoreAsync(TestApp app, IEnumerable<NormalizedSignal> signals)
    {
        var at = app.Clock.UtcNow;
        var started = signals.Select(s => new SpanStart(s, SpanKind.Present, at)).ToList();
        await app.Tracking.ApplyAsync(new SpanDelta { AtUtc = at, State = SessionState.Active, Started = started });
        await app.Tracking.ApplyAsync(new SpanDelta
        {
            AtUtc = at.AddMinutes(10),
            State = SessionState.Active,
            Stopped = [.. started.Select(s => new SpanStop(s.Signal.Identity, SpanKind.Present, at.AddMinutes(10)))],
        });
        app.Clock.Advance(TimeSpan.FromMinutes(15));
    }

    [Fact]
    public async Task Learning_trains_a_model_and_classifies_a_new_similar_signal()
    {
        using var app = new TestApp(new DateTimeOffset(2026, 11, 20, 8, 0, 0, TimeSpan.Zero));
        var acme = await app.TopicAsync("acme");
        var globex = await app.TopicAsync("globex");
        var acmeHosts = Enumerable.Range(1, 6).Select(i => $"srv-app{i:00}.acme.example").ToList();
        var globexHosts = Enumerable.Range(1, 6).Select(i => $"plc-line{i:00}.globex.example").ToList();
        await StoreAsync(app, acmeHosts.Concat(globexHosts).Select(Rdp));
        foreach (var signal in await app.Tracking.GetAllSignalsAsync())
        {
            var topic = signal.Identity.Key.Contains("acme", StringComparison.Ordinal) ? acme.Id : globex.Id;
            await app.Labels.CreateAsync(new Label { SignalId = signal.Id, TopicId = topic });
        }

        var outcome = await app.Services.GetRequiredService<LearningJob>().RunAsync();

        Assert.Equal(12, outcome.Examples);
        Assert.True(outcome.Training.Trained, outcome.Training.SkippedReason);
        var classifier = app.Services.GetRequiredService<ITopicClassifier>();
        Assert.True(classifier.IsReady);
        Assert.True(File.Exists(Path.Combine(app.Paths.ModelDirectory, "topic-model.wtm")));

        // A new acme server shows up.
        await StoreAsync(app, [Rdp("srv-app07.acme.example")]);
        await app.Services.GetRequiredService<IClassificationRefresher>().RefreshAsync();

        var fresh = (await app.Tracking.GetAllSignalsAsync()).Single(s => s.Identity.Key == "srv-app07.acme.example");
        var assignment = (await app.Assignments.GetAllAsync()).Single(a => a.SignalId == fresh.Id && !a.IsScoped);
        var pending = await app.Suggestions.GetAsync(SuggestionStatus.Pending);
        var classified = assignment is { Method: AssignmentMethod.Model, TopicId: var t } && t == acme.Id;
        var suggested = pending.Any(s => s.Kind == SuggestionKind.AssignSignal && s.SignalId == fresh.Id && s.TopicId == acme.Id);
        Assert.True(classified || suggested, $"assignment {assignment.Method}/{assignment.TopicId}, {pending.Count} suggestions");
        Assert.DoesNotContain(pending, s => s.Kind == SuggestionKind.AssignGroup);
    }

    [Fact]
    public async Task Learning_skips_training_below_two_topics_and_never_uses_unknown_signals()
    {
        using var app = new TestApp(new DateTimeOffset(2026, 11, 20, 8, 0, 0, TimeSpan.Zero));
        var acme = await app.TopicAsync("acme");
        var unknown = Enumerable.Range(1, 6).Select(i => Rdp($"srv{i}.acme.example") with { Privacy = PrivacyClass.Unknown });
        await StoreAsync(app, unknown);
        foreach (var signal in await app.Tracking.GetAllSignalsAsync())
        {
            await app.Labels.CreateAsync(new Label { SignalId = signal.Id, TopicId = acme.Id });
        }

        var outcome = await app.Services.GetRequiredService<LearningJob>().RunAsync();

        Assert.Equal(0, outcome.Examples);
        Assert.False(outcome.Training.Trained);
        // Labels still apply.
        Assert.All((await app.Assignments.GetAllAsync()).Where(a => !a.IsScoped), a => Assert.Equal(acme.Id, a.TopicId));
    }

    [Fact]
    public async Task Retention_collapses_old_unknown_signals_and_compacts()
    {
        using var app = new TestApp(new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero));
        await StoreAsync(app, [new NormalizedSignal
        {
            Identity = new SignalKey(SignalSource.Window, "notepad", "wtold-notes.txt - notatnik"),
            DisplayName = "WTOLD-notes.txt - Notatnik",
            Privacy = PrivacyClass.Unknown,
            WindowHandle = 1,
        }]);
        app.Clock.Advance(TimeSpan.FromDays(20));

        var collapsed = await app.Services.GetRequiredService<RetentionJob>().RunAsync();

        Assert.Equal(1, collapsed);
        var signal = Assert.Single(await app.Tracking.GetAllSignalsAsync());
        Assert.Equal(SignalKey.ExpiredKey, signal.Identity.Key);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in Directory.EnumerateFiles(app.Paths.Directory, "worktrace.db*"))
        {
            var text = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file));
            Assert.DoesNotContain("WTOLD", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Refresher_feeds_context_tokens_to_the_model()
    {
        using var app = new TestApp(new DateTimeOffset(2026, 11, 20, 8, 0, 0, TimeSpan.Zero));
        var vpn = new NormalizedSignal
        {
            Identity = new SignalKey(SignalSource.Vpn, "", "acme-vpn"),
            DisplayName = "VPN acme-vpn",
            Privacy = PrivacyClass.Business,
            Attributes = new Dictionary<string, string> { [AttrKeys.Adapter] = "acme-vpn" },
        };
        await StoreAsync(app, [vpn, Rdp("srv-x.acme.example")]);
        var signals = await app.Tracking.GetAllSignalsAsync();

        var tokens = await ClassificationRefresher.ContextTokensAsync(app.Tracking, app.Services, signals, default);

        var rdp = signals.Single(s => s.Source == SignalSource.Rdp);
        Assert.Equal(["vpn:acme-vpn"], tokens[rdp.Id]);
    }
}

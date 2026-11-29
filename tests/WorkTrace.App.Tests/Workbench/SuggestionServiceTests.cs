using WorkTrace.App.Services;
using WorkTrace.App.Workbench;
using WorkTrace.Core.Model;
using static WorkTrace.App.Tests.Workbench.WorkbenchHost;

namespace WorkTrace.App.Tests.Workbench;

public sealed class SuggestionServiceTests
{
    private static async Task<(WorkbenchHost Host, Topic Acme, Topic Globex, Signal A, Signal B, Signal C)> SetupAsync()
    {
        var host = await CreateAsync();
        var acme = await host.TopicAsync("acme");
        var globex = await host.TopicAsync("globex");
        var a = Window("acmecad", "Rysunek obudowy A1");
        var b = Window("acmecad", "Rysunek obudowy B2");
        var c = Window("notes", "Notatki initech");
        await host.FocusAsync(a, At(9, 0), At(9, 30));
        await host.FocusAsync(b, At(9, 30), At(10, 0));
        await host.FocusAsync(c, At(10, 0), At(10, 15));
        await host.Refresher.RefreshAsync();
        return (host, acme, globex, await host.SignalAsync(a), await host.SignalAsync(b), await host.SignalAsync(c));
    }

    private static Task<bool> AddAssignAsync(WorkbenchHost host, Signal signal, Topic topic, double confidence) =>
        host.Suggestions.AddIfNewAsync(new Suggestion
        {
            Kind = SuggestionKind.AssignSignal,
            SignalId = signal.Id,
            TopicId = topic.Id,
            Confidence = confidence,
            Evidence = "Model przewiduje ten temat.",
            DedupKey = $"assign:{signal.Id}:{topic.Id}",
        });

    private static async Task<Suggestion> PendingAsync(WorkbenchHost host, SuggestionKind kind) =>
        (await host.Suggestions.GetAsync(SuggestionStatus.Pending)).Single(s => s.Kind == kind);

    [Fact]
    public async Task Accepting_an_assign_suggestion_creates_an_unscoped_label_and_assigns()
    {
        var (host, acme, _, a, _, _) = await SetupAsync();
        await using var _host = host;
        await AddAssignAsync(host, a, acme, 0.7);

        var view = await host.SuggestionService.GetAsync();
        var row = Assert.Single(view.Signals);
        Assert.Equal("acme", row.TopicPath);
        Assert.Equal("model jeszcze nie wytrenowany", view.ModelLine);

        await host.SuggestionService.AcceptSignalAsync(row.Id);

        var label = Assert.Single(await host.Labels.GetForSignalAsync(a.Id));
        Assert.Equal(acme.Id, label.TopicId);
        Assert.False(label.IsScoped);
        Assert.Equal("zaakceptowana sugestia", label.Note);
        Assert.Equal(SuggestionStatus.Accepted, (await host.Suggestions.FindAsync(row.Id))!.Status);
        Assert.Equal(acme.Id, (await host.UnscopedAsync(a.Id))!.TopicId);
        Assert.Empty((await host.SuggestionService.GetAsync()).Signals);
    }

    [Fact]
    public async Task Accepting_with_another_topic_uses_that_topic()
    {
        var (host, acme, globex, a, _, _) = await SetupAsync();
        await using var _host = host;
        await AddAssignAsync(host, a, acme, 0.7);
        var s = await PendingAsync(host, SuggestionKind.AssignSignal);

        await host.SuggestionService.AcceptSignalAsync(s.Id, globex.Id);

        Assert.Equal(globex.Id, (await host.UnscopedAsync(a.Id))!.TopicId);
        Assert.Equal(SuggestionStatus.Accepted, (await host.Suggestions.FindAsync(s.Id))!.Status);
    }

    [Fact]
    public async Task Rejecting_an_assign_suggestion_changes_nothing_but_the_status()
    {
        var (host, acme, _, a, _, _) = await SetupAsync();
        await using var _host = host;
        await AddAssignAsync(host, a, acme, 0.7);
        var s = await PendingAsync(host, SuggestionKind.AssignSignal);

        await host.SuggestionService.RejectAsync(s.Id);

        Assert.Equal(SuggestionStatus.Rejected, (await host.Suggestions.FindAsync(s.Id))!.Status);
        Assert.Empty(await host.Labels.GetAllAsync());
        Assert.Equal(Disposition.Unassigned, (await host.UnscopedAsync(a.Id))!.Disposition);
        Assert.Equal(0, (await host.SuggestionService.GetAsync()).Count);
    }

    [Fact]
    public async Task Accepting_a_rule_suggestion_creates_a_mined_enabled_rule()
    {
        var (host, acme, _, a, b, c) = await SetupAsync();
        await using var _host = host;
        var proposed = new Rule
        {
            Action = RuleAction.AssignTopic,
            TopicId = acme.Id,
            Field = RuleField.Text,
            Match = MatchType.Contains,
            Pattern = "obudowy",
            Priority = 200,
            Origin = RuleOrigin.Mined,
            Enabled = false,
        };
        await host.Suggestions.AddIfNewAsync(new Suggestion
        {
            Kind = SuggestionKind.NewRule,
            TopicId = acme.Id,
            PayloadJson = SuggestionPayload.Serialize(new NewRulePayload(proposed, 4, 1.0)),
            Confidence = 1.0,
            Evidence = "Tekst zawierający „obudowy”: 4 z 4 potwierdzonych sygnałów należy do tego tematu (100%).",
            DedupKey = "rule:AssignTopic::Text:Contains:obudowy:" + acme.Id,
        });

        var row = Assert.Single((await host.SuggestionService.GetAsync()).Rules);
        Assert.Equal("przypisz temat „acme”, gdy tekst zawiera „obudowy”", row.Description);

        await host.SuggestionService.AcceptRuleAsync(row.Id);

        var rule = Assert.Single(await host.Rules.GetAllAsync());
        Assert.Equal(RuleOrigin.Mined, rule.Origin);
        Assert.True(rule.Enabled);
        Assert.Equal("obudowy", rule.Pattern);
        Assert.Equal(200, rule.Priority);
        Assert.Equal(SuggestionStatus.Accepted, (await host.Suggestions.FindAsync(row.Id))!.Status);
        Assert.Equal(AssignmentMethod.Rule, (await host.UnscopedAsync(a.Id))!.Method);
        Assert.Equal(acme.Id, (await host.UnscopedAsync(b.Id))!.TopicId);
        Assert.Equal(Disposition.Unassigned, (await host.UnscopedAsync(c.Id))!.Disposition);
    }

    [Fact]
    public async Task Accepting_a_rule_suggestion_takes_the_signals_it_covers_out_of_triage_at_once()
    {
        await using var host = await CreateAsync();
        var acme = await host.TopicAsync("acme");
        var ticket = Tab("tickets.acme.example", "Zgłoszenie 42");
        var backlog = Tab("tickets.acme.example", "Lista zgłoszeń");
        var news = Tab("news.example", "Wiadomości dnia");
        var portal = Tab("tickets.acme.example", "Panel klienta", PrivacyClass.Business);
        await host.FocusAsync(ticket, At(9, 0), At(9, 30));
        await host.FocusAsync(backlog, At(9, 30), At(10, 0));
        await host.FocusAsync(news, At(10, 0), At(10, 15));
        await host.FocusAsync(portal, At(10, 15), At(10, 30));
        await host.Refresher.RefreshAsync();
        var before = await host.Triage.GetAsync();
        Assert.Equal(3, before.UnknownTotal);
        Assert.Equal(1, before.UnassignedTotal);
        var proposed = new Rule
        {
            Action = RuleAction.AssignTopic,
            TopicId = acme.Id,
            Field = RuleField.Domain,
            Match = MatchType.Equals,
            Pattern = "tickets.acme.example",
            Origin = RuleOrigin.Mined,
        };
        await host.Suggestions.AddIfNewAsync(new Suggestion
        {
            Kind = SuggestionKind.NewRule,
            TopicId = acme.Id,
            PayloadJson = SuggestionPayload.Serialize(new NewRulePayload(proposed, 3, 1.0)),
            DedupKey = "rule:AssignTopic::Domain:Equals:tickets.acme.example:" + acme.Id,
        });
        var row = Assert.Single((await host.SuggestionService.GetAsync()).Rules);
        host.Changes.Clear();

        var assigned = await host.SuggestionService.AcceptRuleAsync(row.Id);

        // No further refresh: the queue follows the rule when the call returns.
        Assert.Equal(3, assigned);
        var after = await host.Triage.GetAsync();
        Assert.Equal((await host.SignalAsync(news)).Id, Assert.Single(after.Unknown).SignalId);
        Assert.Equal(1, after.UnknownTotal);
        Assert.Empty(after.Unassigned);
        Assert.Equal(1, (await host.Counters.GetAsync()).Unknown);
        foreach (var covered in new[] { ticket, backlog, portal })
        {
            var signal = await host.SignalAsync(covered);
            Assert.Equal(PrivacyClass.Business, signal.Privacy);
            var assignment = await host.UnscopedAsync(signal.Id);
            Assert.Equal(AssignmentMethod.Rule, assignment!.Method);
            Assert.Equal(acme.Id, assignment.TopicId);
        }

        Assert.Equal(PrivacyClass.Unknown, (await host.SignalAsync(news)).Privacy);
        Assert.Contains(AppChange.Data, host.Changes);
    }

    [Fact]
    public async Task Rejecting_a_rule_suggestion_creates_no_rule()
    {
        var (host, acme, _, _, _, _) = await SetupAsync();
        await using var _host = host;
        var proposed = new Rule { Action = RuleAction.AssignTopic, TopicId = acme.Id, Field = RuleField.Process, Match = MatchType.Equals, Pattern = "acmecad" };
        await host.Suggestions.AddIfNewAsync(new Suggestion
        {
            Kind = SuggestionKind.NewRule,
            TopicId = acme.Id,
            PayloadJson = SuggestionPayload.Serialize(new NewRulePayload(proposed, 3, 1.0)),
            DedupKey = "rule:test",
        });
        var s = await PendingAsync(host, SuggestionKind.NewRule);

        await host.SuggestionService.RejectAsync(s.Id);

        Assert.Empty(await host.Rules.GetAllAsync());
        Assert.Equal(SuggestionStatus.Rejected, (await host.Suggestions.FindAsync(s.Id))!.Status);
    }

    [Fact]
    public async Task Accepting_a_group_suggestion_labels_every_listed_signal()
    {
        var (host, acme, globex, a, b, c) = await SetupAsync();
        await using var _host = host;
        await host.Suggestions.AddIfNewAsync(new Suggestion
        {
            Kind = SuggestionKind.AssignGroup,
            TopicId = null,
            PayloadJson = SuggestionPayload.Serialize(new AssignGroupPayload("token", "obudowy", [a.Id, b.Id], 3600)),
            DedupKey = "group:token:obudowy",
        });

        var row = Assert.Single((await host.SuggestionService.GetAsync()).Groups);
        Assert.Null(row.TopicId);
        Assert.Equal(TimeSpan.FromHours(1), row.TotalFocused);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.SuggestionService.AcceptGroupAsync(row.Id));

        Assert.Equal(2, await host.SuggestionService.AcceptGroupAsync(row.Id, globex.Id));

        Assert.Equal(globex.Id, (await host.UnscopedAsync(a.Id))!.TopicId);
        Assert.Equal(globex.Id, (await host.UnscopedAsync(b.Id))!.TopicId);
        Assert.Equal(Disposition.Unassigned, (await host.UnscopedAsync(c.Id))!.Disposition);
        Assert.Equal(SuggestionStatus.Accepted, (await host.Suggestions.FindAsync(row.Id))!.Status);
        _ = acme;
    }

    [Fact]
    public async Task Rejecting_a_group_suggestion_labels_nothing()
    {
        var (host, acme, _, a, b, _) = await SetupAsync();
        await using var _host = host;
        await host.Suggestions.AddIfNewAsync(new Suggestion
        {
            Kind = SuggestionKind.AssignGroup,
            TopicId = acme.Id,
            PayloadJson = SuggestionPayload.Serialize(new AssignGroupPayload("token", "obudowy", [a.Id, b.Id], 3600)),
            DedupKey = "group:token:obudowy",
        });
        var s = await PendingAsync(host, SuggestionKind.AssignGroup);

        await host.SuggestionService.RejectAsync(s.Id);

        Assert.Empty(await host.Labels.GetAllAsync());
        Assert.Equal(SuggestionStatus.Rejected, (await host.Suggestions.FindAsync(s.Id))!.Status);
    }

    [Fact]
    public async Task Bulk_accept_takes_only_suggestions_at_or_above_ninety_percent()
    {
        var (host, acme, globex, a, b, c) = await SetupAsync();
        await using var _host = host;
        await AddAssignAsync(host, a, acme, 0.95);
        await AddAssignAsync(host, b, acme, 0.90);
        await AddAssignAsync(host, c, globex, 0.89);

        Assert.Equal(2, await host.SuggestionService.AcceptAllSignalsAsync());

        Assert.Equal(acme.Id, (await host.UnscopedAsync(a.Id))!.TopicId);
        Assert.Equal(acme.Id, (await host.UnscopedAsync(b.Id))!.TopicId);
        Assert.Equal(Disposition.Unassigned, (await host.UnscopedAsync(c.Id))!.Disposition);
        var remaining = Assert.Single((await host.SuggestionService.GetAsync()).Signals);
        Assert.Equal(c.Id, remaining.SignalId);
    }

    [Fact]
    public async Task Stale_suggestions_are_not_shown()
    {
        var (host, acme, globex, a, _, _) = await SetupAsync();
        await using var _host = host;
        await AddAssignAsync(host, a, acme, 0.7);
        await host.Triage.AssignAsync(a.Id, globex.Id, null);

        Assert.Empty((await host.SuggestionService.GetAsync()).Signals);
        Assert.Equal(0, await host.SuggestionService.CountAsync());
    }

    [Fact]
    public void Model_line_describes_a_trained_model()
    {
        var line = SuggestionService.ModelLine(new FakeClassifier(new ModelInfo(At(8, 0), 120, 6, 0.874)), Zone);

        Assert.Equal("Model wytrenowany 02.03.2026 08:00: 120 przykładów, 6 tematów, trafność 87% (walidacja krzyżowa).", line);
    }

    private sealed class FakeClassifier(ModelInfo info) : WorkTrace.Core.Abstractions.ITopicClassifier
    {
        public bool IsReady => true;

        public ModelInfo? Info => info;

        public TopicPrediction? Predict(SignalFeatures features) => null;

        public TrainingReport Train(IReadOnlyList<TrainingExample> examples, TrackerSettings settings) => new(false, "test", null);
    }
}

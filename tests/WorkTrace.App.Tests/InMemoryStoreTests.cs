using WorkTrace.App.Demo;
using WorkTrace.App.Reports;
using WorkTrace.App.Services;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests;

public sealed class InMemoryStoreTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 23, 9, 0, 0, TimeSpan.Zero);
    private readonly TestApp _app = new(T0);

    [Fact]
    public async Task Topic_create_assigns_id_and_created_time()
    {
        var topic = await _app.TopicAsync("acme");

        Assert.True(topic.Id > 0);
        Assert.Equal(T0, topic.CreatedUtc);
        Assert.Equal(topic, await _app.Topics.FindAsync(topic.Id));
    }

    [Fact]
    public async Task Referenced_topics_cannot_be_deleted()
    {
        var parent = await _app.TopicAsync("acme");
        var child = await _app.TopicAsync("Projekt", parent.Id);
        var free = await _app.TopicAsync("wolny");
        await _app.Manual.CreateAsync(new ManualEntry { TopicId = child.Id, StartUtc = T0, EndUtc = T0.AddHours(1) });

        await Assert.ThrowsAsync<InvalidOperationException>(() => _app.Topics.DeleteAsync(parent.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _app.Topics.DeleteAsync(child.Id));
        await _app.Topics.DeleteAsync(free.Id);

        Assert.Null(await _app.Topics.FindAsync(free.Id));
        var references = new TopicReferences(_app.Topics, _app.Labels, _app.Rules, _app.Pins, _app.Manual, _app.Suggestions);
        var referenced = await references.GetReferencedAsync();
        Assert.Contains(parent.Id, referenced);
        Assert.Contains(child.Id, referenced);
    }

    [Fact]
    public async Task Topic_cannot_become_its_own_ancestor()
    {
        var parent = await _app.TopicAsync("acme");
        var child = await _app.TopicAsync("Projekt", parent.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _app.Topics.UpdateAsync(parent with { ParentId = child.Id }));
    }

    [Fact]
    public async Task Rules_are_ordered_by_priority_then_id()
    {
        Rule R(int priority) => new() { Action = RuleAction.Ignore, Field = RuleField.Process, Match = MatchType.Equals, Pattern = "x", Priority = priority };
        var late = await _app.Rules.CreateAsync(R(200));
        var first = await _app.Rules.CreateAsync(R(10));
        var tieA = await _app.Rules.CreateAsync(R(100));
        var tieB = await _app.Rules.CreateAsync(R(100));

        Assert.Equal([first.Id, tieA.Id, tieB.Id, late.Id], (await _app.Rules.GetAllAsync()).Select(r => r.Id));

        await _app.Rules.UpdateAsync(late with { Priority = 1 });
        Assert.Equal(late.Id, (await _app.Rules.GetAllAsync())[0].Id);
        await _app.Rules.DeleteAsync(late.Id);
        Assert.Equal(3, (await _app.Rules.GetAllAsync()).Count);
    }

    [Fact]
    public async Task Only_one_manual_entry_may_run()
    {
        await _app.Manual.CreateAsync(new ManualEntry { StartUtc = T0 });

        await Assert.ThrowsAsync<InvalidOperationException>(() => _app.Manual.CreateAsync(new ManualEntry { StartUtc = T0.AddMinutes(1) }));
        var closed = await _app.Manual.CreateAsync(new ManualEntry { StartUtc = T0.AddHours(-2), EndUtc = T0.AddHours(-1) });
        Assert.False(closed.IsRunning);
        await Assert.ThrowsAsync<ArgumentException>(() => _app.Manual.CreateAsync(new ManualEntry { StartUtc = T0, EndUtc = T0.AddHours(-1) }));
    }

    [Fact]
    public async Task Running_entries_overlap_everything_after_their_start()
    {
        var running = await _app.Manual.CreateAsync(new ManualEntry { StartUtc = T0 });
        await _app.Manual.CreateAsync(new ManualEntry { StartUtc = T0.AddHours(-3), EndUtc = T0.AddHours(-2) });

        Assert.Equal([running.Id], (await _app.Manual.GetAsync(T0.AddDays(5), T0.AddDays(6))).Select(m => m.Id));
        Assert.Equal(2, (await _app.Manual.GetAsync(T0.AddHours(-4), T0.AddHours(1))).Count);
        Assert.Empty(await _app.Manual.GetAsync(T0.AddHours(-2), T0));
    }

    [Fact]
    public async Task Pin_start_returns_the_existing_active_pin()
    {
        var first = await _app.Pins.StartAsync(7, "a", T0);
        var second = await _app.Pins.StartAsync(7, "b", T0.AddMinutes(5));
        Assert.Equal(first, second);

        await _app.Pins.StopAsync(first.Id, T0.AddMinutes(30));
        Assert.Empty(await _app.Pins.GetActiveAsync());
        var third = await _app.Pins.StartAsync(7, null, T0.AddHours(1));
        Assert.NotEqual(first.Id, third.Id);
    }

    [Fact]
    public async Task Settings_default_and_round_trip()
    {
        var defaults = new TrackerSettings();
        var initial = await _app.Settings.GetAsync();
        Assert.Equal(defaults with { Activities = initial.Activities, DisabledCollectors = initial.DisabledCollectors }, initial);
        Assert.Equal(defaults.Activities, initial.Activities);

        await _app.Settings.SaveAsync(new TrackerSettings { DecayMinutes = 42 });

        Assert.Equal(42, (await _app.Settings.GetAsync()).DecayMinutes);
    }

    [Fact]
    public async Task Unscoped_label_replaces_the_previous_unscoped_label()
    {
        await _app.Labels.CreateAsync(new Label { SignalId = 1, TopicId = 10 });
        await _app.Labels.CreateAsync(new Label { SignalId = 1, TopicId = 11, FromUtc = T0, ToUtc = T0.AddHours(1) });
        await _app.Labels.CreateAsync(new Label { SignalId = 1, TopicId = 12 });

        var labels = await _app.Labels.GetForSignalAsync(1);
        Assert.Equal([11L, 12], labels.Select(l => l.TopicId).Order());
    }

    [Fact]
    public async Task Suggestions_are_deduplicated_across_statuses()
    {
        var suggestion = new Suggestion { Kind = SuggestionKind.AssignSignal, SignalId = 1, TopicId = 2, DedupKey = "assign:1:2" };

        Assert.True(await _app.Suggestions.AddIfNewAsync(suggestion));
        var stored = (await _app.Suggestions.GetAsync(SuggestionStatus.Pending)).Single();
        await _app.Suggestions.SetStatusAsync(stored.Id, SuggestionStatus.Rejected);

        Assert.False(await _app.Suggestions.AddIfNewAsync(suggestion));
        Assert.Empty(await _app.Suggestions.GetAsync(SuggestionStatus.Pending));
    }

    [Fact]
    public async Task Tracking_store_applies_deltas_and_heartbeats()
    {
        var signal = new NormalizedSignal
        {
            Identity = new SignalKey(SignalSource.Rdp, "mstsc", "srv01.acme.example"),
            DisplayName = "srv01",
            Privacy = PrivacyClass.Business,
            Attributes = new Dictionary<string, string> { [AttrKeys.Host] = "srv01.acme.example", [AttrKeys.CommandLine] = "mstsc /v:x" },
        };
        await _app.Tracking.ApplyAsync(new SpanDelta
        {
            AtUtc = T0,
            State = SessionState.Active,
            Started = [new SpanStart(signal, SpanKind.Focused, T0), new SpanStart(signal, SpanKind.Present, T0)],
        });
        await _app.Tracking.ApplyAsync(new SpanDelta { AtUtc = T0.AddSeconds(2), State = SessionState.Active });
        await _app.Tracking.ApplyAsync(new SpanDelta
        {
            AtUtc = T0.AddSeconds(4),
            State = SessionState.Idle,
            Stopped = [new SpanStop(signal.Identity, SpanKind.Focused, T0.AddSeconds(4))],
        });
        await _app.Tracking.ApplyAsync(new SpanDelta { AtUtc = T0.AddSeconds(6), State = SessionState.Idle });

        var stored = (await _app.Tracking.GetAllSignalsAsync()).Single();
        Assert.False(stored.Attributes.ContainsKey(AttrKeys.CommandLine));
        var spans = await _app.Tracking.GetSpansAsync(T0, T0.AddMinutes(1));
        Assert.Equal(T0.AddSeconds(4), spans.Single(s => s.Kind == SpanKind.Focused).EndUtc);
        Assert.Equal(T0.AddSeconds(6), spans.Single(s => s.Kind == SpanKind.Present).EndUtc);
        var states = await _app.Tracking.GetSessionStatesAsync(T0, T0.AddMinutes(1));
        Assert.Equal([SessionState.Active, SessionState.Idle], states.Select(s => s.State));
        Assert.Equal(T0.AddSeconds(4), states[0].EndUtc);
        Assert.Equal(T0.AddSeconds(6), states[1].EndUtc);

        var usage = (await _app.Tracking.GetUsageAsync(T0, T0.AddMinutes(1))).Single();
        Assert.Equal(TimeSpan.FromSeconds(4), usage.Focused);
        Assert.Equal(TimeSpan.FromSeconds(6), usage.Present);
    }

    [Fact]
    public async Task Scrub_moves_durations_to_the_private_placeholder()
    {
        var id = _app.Signal(SignalSource.BrowserTab, "bank.example");
        _app.Focus(id, T0, T0.AddMinutes(10));
        await _app.Labels.CreateAsync(new Label { SignalId = id, TopicId = 1 });

        await _app.Tracking.ScrubSignalAsync(id);

        Assert.Null(await _app.Tracking.FindSignalAsync(id));
        Assert.Empty(await _app.Labels.GetForSignalAsync(id));
        var placeholder = (await _app.Tracking.GetAllSignalsAsync()).Single();
        Assert.Equal(SignalKey.PrivateKey, placeholder.Identity.Key);
        Assert.All(await _app.Tracking.GetSpansAsync(T0, T0.AddHours(1)), s => Assert.Equal(placeholder.Id, s.SignalId));
    }

    [Fact]
    public async Task Demo_seed_is_synthetic_and_produces_a_report()
    {
        var now = new DateTimeOffset(2026, 11, 27, 14, 0, 0, TimeSpan.Zero);
        var app = new TestApp(now);
        DemoSeeder.Seed(app.Db, now, TestApp.Zone);

        var topics = await app.Topics.GetAllAsync();
        Assert.Contains(topics, t => t.Name == "acme" && t.ParentId is null);
        Assert.Contains(topics, t => t.Name == "globex");
        Assert.Contains(topics, t => t.Name == "initech");
        var tree = new TopicTree(topics);
        Assert.Contains(topics, t => tree.DepthOf(t.Id) == 2);
        Assert.Contains(await app.Manual.GetAsync(now.AddDays(-14), now), m => m.Activity == "lutowanie");
        Assert.Contains(await app.Rules.GetAllAsync(), r => r.Action == RuleAction.MarkPrivate);
        Assert.Contains(await app.Rules.GetAllAsync(), r => r.Action == RuleAction.AssignTopic);
        Assert.NotEmpty(await app.Pins.GetActiveAsync());
        var signals = await app.Tracking.GetAllSignalsAsync();
        Assert.All(signals.SelectMany(s => s.Attributes.Values),
            v => Assert.True(v.Contains(".example") || !v.Contains('.') || v.EndsWith(".xlsx"), v));
        var states = await app.Tracking.GetSessionStatesAsync(now.AddDays(-14), now);
        Assert.Contains(states, s => s.State == SessionState.Idle);
        Assert.Contains(states, s => s.State == SessionState.Locked);
        Assert.All(await app.Tracking.GetSpansAsync(now.AddDays(-15), now.AddDays(1)), s => Assert.True(s.EndUtc <= now && s.StartUtc < s.EndUtc));

        var report = await app.Reports.BuildAsync(new ReportRequest(new DateOnly(2026, 11, 16), new DateOnly(2026, 11, 27), AllocationMode.Weighted, RoundingRule.None));
        Assert.True(report.TopicTotal > TimeSpan.FromHours(20));
        Assert.True(report.OtherRows[0].Total > TimeSpan.Zero); // unassigned
        Assert.True(report.OtherRows[1].Total > TimeSpan.Zero); // private
        Assert.True(report.TopicRows.Single(r => r.Name == "globex").Manual > TimeSpan.Zero);
    }

    [Fact]
    public void Demo_rule_matcher_validates_and_matches()
    {
        var matcher = new SimpleRuleMatcher();
        Rule Rule(RuleAction action, RuleField field, MatchType match, string pattern, long? topic = null) =>
            new() { Action = action, Field = field, Match = match, Pattern = pattern, TopicId = topic };
        var facts = new Core.Abstractions.SignalFacts(SignalSource.Rdp, "mstsc", "srv01",
            new Dictionary<string, string> { [AttrKeys.Host] = "srv01.acme.example", [AttrKeys.Ip] = "10.20.3.4" });

        Assert.NotNull(matcher.Validate(Rule(RuleAction.AssignTopic, RuleField.Host, MatchType.Suffix, "acme.example")));
        Assert.NotNull(matcher.Validate(Rule(RuleAction.Ignore, RuleField.Host, MatchType.Regex, "(")));
        Assert.NotNull(matcher.Validate(Rule(RuleAction.Ignore, RuleField.Text, MatchType.Cidr, "10.0.0.0/8")));
        Assert.NotNull(matcher.Validate(Rule(RuleAction.Ignore, RuleField.Text, MatchType.Contains, " ")));
        Assert.Null(matcher.Validate(Rule(RuleAction.AssignTopic, RuleField.Host, MatchType.Suffix, "acme.example", 1)));

        Assert.True(matcher.IsMatch(Rule(RuleAction.Ignore, RuleField.Host, MatchType.Suffix, ".ACME.example"), facts));
        Assert.True(matcher.IsMatch(Rule(RuleAction.Ignore, RuleField.Ip, MatchType.Cidr, "10.20.0.0/16"), facts));
        Assert.True(matcher.IsMatch(Rule(RuleAction.Ignore, RuleField.Any, MatchType.Glob, "srv??.*"), facts));
        Assert.False(matcher.IsMatch(Rule(RuleAction.Ignore, RuleField.Host, MatchType.Regex, "("), facts));
        Assert.False(matcher.IsMatch(Rule(RuleAction.Ignore, RuleField.Host, MatchType.Equals, "srv01.acme.example") with { Source = SignalSource.Ssh }, facts));
    }
}

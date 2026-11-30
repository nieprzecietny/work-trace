using System.Text;
using Microsoft.Data.Sqlite;
using WorkTrace.App.Services;
using WorkTrace.App.Workbench;
using WorkTrace.Core.Model;
using static WorkTrace.App.Tests.Workbench.WorkbenchHost;

namespace WorkTrace.App.Tests.Workbench;

public sealed class TriageServiceTests
{
    [Fact]
    public async Task Work_with_topic_sets_business_creates_the_label_and_assigns_after_refresh()
    {
        await using var host = await CreateAsync();
        var acme = await host.TopicAsync("acme");
        var tab = Tab("tickets.acme.example", "Zgłoszenie 42 – acme");
        await host.FocusAsync(tab, At(9, 0), At(10, 0));
        var signal = await host.SignalAsync(tab);

        var before = await host.Triage.GetAsync();
        Assert.Equal(signal.Id, Assert.Single(before.Unknown).SignalId);
        Assert.Equal(TimeSpan.FromHours(1), before.Unknown[0].Focused);

        await host.Triage.MarkWorkAsync(signal.Id, acme.Id, "wsparcie klienta");

        Assert.Equal(PrivacyClass.Business, (await host.Tracking.FindSignalAsync(signal.Id))!.Privacy);
        var label = Assert.Single(await host.Labels.GetForSignalAsync(signal.Id));
        Assert.Equal(acme.Id, label.TopicId);
        Assert.Equal("wsparcie klienta", label.Note);
        var assignment = await host.UnscopedAsync(signal.Id);
        Assert.Equal(Disposition.Topic, assignment!.Disposition);
        Assert.Equal(acme.Id, assignment.TopicId);
        Assert.Equal(AssignmentMethod.Label, assignment.Method);
        Assert.Contains(AppChange.Data, host.Changes);

        var after = await host.Triage.GetAsync();
        Assert.Empty(after.Unknown);
        Assert.Empty(after.Unassigned);
    }

    [Fact]
    public async Task Work_without_topic_moves_the_signal_to_unassigned()
    {
        await using var host = await CreateAsync();
        var tab = Tab("wiki.globex.example", "Globex wiki");
        await host.FocusAsync(tab, At(9, 0), At(9, 30));
        var signal = await host.SignalAsync(tab);

        await host.Triage.MarkWorkWithoutTopicAsync(signal.Id);

        var view = await host.Triage.GetAsync();
        Assert.Empty(view.Unknown);
        Assert.Equal(signal.Id, Assert.Single(view.Unassigned).SignalId);
        Assert.Empty(await host.Labels.GetForSignalAsync(signal.Id));
    }

    [Fact]
    public async Task Private_with_rule_scrubs_the_signal_everywhere_in_the_database_file_and_keeps_the_duration()
    {
        const string Secret = "WTFIXTURE-holiday-photos-7731";
        await using var host = await CreateAsync();
        var tab = Tab("photos.example", $"Album {Secret}");
        var sibling = Tab("photos.example", $"Other {Secret}-b");
        var work = Window("acmecad", "Projekt acme");
        await host.FocusAsync(tab, At(9, 0), At(9, 40));
        await host.FocusAsync(sibling, At(9, 40), At(9, 50));
        await host.FocusAsync(work, At(9, 50), At(10, 0));
        var signal = await host.SignalAsync(tab);

        var scrubbed = await host.Triage.MarkPrivateAsync(signal.Id, createRule: true);

        Assert.Equal(2, scrubbed);
        var signals = await host.Tracking.GetAllSignalsAsync();
        Assert.DoesNotContain(signals, s => s.DisplayName.Contains(Secret, StringComparison.Ordinal));
        Assert.Null(await host.Tracking.FindSignalAsync(signal.Id));

        var rule = Assert.Single(await host.Rules.GetAllAsync());
        Assert.Equal(RuleAction.MarkPrivate, rule.Action);
        Assert.Equal(RuleField.Domain, rule.Field);
        Assert.Equal(MatchType.Equals, rule.Match);
        Assert.Equal("photos.example", rule.Pattern);
        Assert.Equal(SignalSource.BrowserTab, rule.Source);
        Assert.True(rule.Enabled);

        var placeholder = signals.Single(s => s.Identity == SignalKey.PrivatePlaceholder(SignalSource.BrowserTab));
        var usage = (await host.Tracking.GetUsageAsync(At(0, 0), At(23, 0))).Single(u => u.SignalId == placeholder.Id);
        Assert.Equal(TimeSpan.FromMinutes(50), usage.Focused);
        Assert.Equal(PrivacyClass.Private, placeholder.Privacy);

        // The work signal is untouched.
        Assert.Contains(signals, s => s.Identity == work.Identity);

        AssertNotInDatabaseFiles(host.DatabasePath, Secret);
    }

    [Fact]
    public async Task Private_without_rule_scrubs_only_that_signal()
    {
        await using var host = await CreateAsync();
        var tab = Tab("news.example", "Wiadomości dnia");
        var sibling = Tab("news.example", "Sport");
        await host.FocusAsync(tab, At(9, 0), At(9, 10));
        await host.FocusAsync(sibling, At(9, 10), At(9, 20));
        var signal = await host.SignalAsync(tab);

        Assert.Equal(1, await host.Triage.MarkPrivateAsync(signal.Id, createRule: false));

        Assert.Null(await host.Tracking.FindSignalAsync(signal.Id));
        Assert.NotNull(await host.SignalAsync(sibling));
        Assert.Empty(await host.Rules.GetAllAsync());
    }

    [Fact]
    public async Task Ignore_with_rule_uses_the_process_of_a_window()
    {
        await using var host = await CreateAsync();
        var game = Window("solitaire", "Pasjans", PrivacyClass.Unknown);
        var other = Window("solitaire", "Pasjans – statystyki", PrivacyClass.Unknown);
        await host.FocusAsync(game, At(12, 0), At(12, 15));
        await host.FocusAsync(other, At(12, 15), At(12, 20));
        var signal = await host.SignalAsync(game);

        Assert.Equal(2, await host.Triage.IgnoreAsync(signal.Id, createRule: true));

        Assert.Equal(PrivacyClass.Ignored, (await host.SignalAsync(game)).Privacy);
        Assert.Equal(PrivacyClass.Ignored, (await host.SignalAsync(other)).Privacy);
        var rule = Assert.Single(await host.Rules.GetAllAsync());
        Assert.Equal(RuleAction.Ignore, rule.Action);
        Assert.Equal(RuleField.Process, rule.Field);
        Assert.Equal("solitaire", rule.Pattern);
        Assert.Equal(SignalSource.Window, rule.Source);
        Assert.Equal(Disposition.Ignored, (await host.UnscopedAsync(signal.Id))!.Disposition);
        Assert.Empty((await host.Triage.GetAsync()).Unknown);
    }

    [Fact]
    public async Task Whole_domain_is_work_creates_a_business_rule_and_marks_existing_signals()
    {
        await using var host = await CreateAsync();
        var a = Tab("portal.initech.example", "Initech – zamówienia");
        var b = Tab("portal.initech.example", "Initech – faktury");
        var c = Tab("video.example", "Film");
        await host.FocusAsync(a, At(9, 0), At(9, 10));
        await host.FocusAsync(b, At(9, 10), At(9, 20));
        await host.FocusAsync(c, At(9, 20), At(9, 30));

        Assert.Equal(2, await host.Triage.MarkDomainBusinessAsync((await host.SignalAsync(a)).Id));

        Assert.Equal(PrivacyClass.Business, (await host.SignalAsync(a)).Privacy);
        Assert.Equal(PrivacyClass.Business, (await host.SignalAsync(b)).Privacy);
        Assert.Equal(PrivacyClass.Unknown, (await host.SignalAsync(c)).Privacy);
        var rule = Assert.Single(await host.Rules.GetAllAsync());
        Assert.Equal(RuleAction.MarkBusiness, rule.Action);
        Assert.Equal(RuleField.Domain, rule.Field);
        Assert.Equal("portal.initech.example", rule.Pattern);
    }

    [Fact]
    public async Task Unknown_rows_show_the_days_left_before_retention()
    {
        await using var host = await CreateAsync();
        await host.Settings.SaveAsync(new TrackerSettings { UnknownRetentionDays = 14 });
        var tab = Tab("forum.example", "Forum");
        await host.FocusAsync(tab, At(9, 0), At(9, 10));
        host.Clock.UtcNow = At(9, 10).AddDays(3).AddHours(1);

        var view = await host.Triage.GetAsync();

        Assert.Equal(14, view.RetentionDays);
        Assert.Equal(11, Assert.Single(view.Unknown).DaysLeft);
        Assert.Equal("domena „forum.example”", view.Unknown[0].GateRule!.Description);
    }

    [Fact]
    public async Task Group_assignment_with_rule_labels_every_signal_and_creates_an_assign_rule()
    {
        await using var host = await CreateAsync();
        var acme = await host.TopicAsync("acme");
        var ops = Ssh("jump.acme.test") with { Identity = new SignalKey(SignalSource.Ssh, "putty", "ops@jump.acme.test") };
        var root = Ssh("jump.acme.test") with { Identity = new SignalKey(SignalSource.Ssh, "putty", "root@jump.acme.test") };
        await host.FocusAsync(ops, At(9, 0), At(10, 0));
        await host.FocusAsync(root, At(10, 0), At(10, 30));
        await host.Refresher.RefreshAsync();

        var view = await host.Triage.GetAsync();
        var group = Assert.Single(view.Groups);
        Assert.Equal(AttrKeys.Host, group.Field);
        Assert.Equal("jump.acme.test", group.Value);
        Assert.Equal(2, group.SignalIds.Count);
        Assert.Equal(TimeSpan.FromMinutes(90), group.TotalFocused);

        var labelled = await host.Triage.AssignGroupAsync(group.Field, group.Value, group.SignalIds, acme.Id, "serwer skokowy", createRule: true);

        Assert.Equal(2, labelled);
        foreach (var id in group.SignalIds)
        {
            Assert.Equal(acme.Id, Assert.Single(await host.Labels.GetForSignalAsync(id)).TopicId);
        }

        var rule = Assert.Single(await host.Rules.GetAllAsync());
        Assert.Equal(RuleAction.AssignTopic, rule.Action);
        Assert.Equal(RuleField.Host, rule.Field);
        Assert.Equal(MatchType.Equals, rule.Match);
        Assert.Equal("jump.acme.test", rule.Pattern);
        Assert.Equal(acme.Id, rule.TopicId);

        // A new signal with the same host is now assigned by the rule.
        var third = Ssh("jump.acme.test") with { Identity = new SignalKey(SignalSource.Ssh, "putty", "deploy@jump.acme.test") };
        await host.FocusAsync(third, At(11, 0), At(11, 10));
        await host.Refresher.RefreshAsync();
        var assignment = await host.UnscopedAsync((await host.SignalAsync(third)).Id);
        Assert.Equal(AssignmentMethod.Rule, assignment!.Method);
        Assert.Equal(acme.Id, assignment.TopicId);
    }

    [Fact]
    public async Task A_signal_captured_after_a_topic_rule_was_made_does_not_wait_in_the_queue()
    {
        await using var host = await CreateAsync();
        var acme = await host.TopicAsync("acme");
        await host.Rules.CreateAsync(new Rule
        {
            Action = RuleAction.AssignTopic,
            TopicId = acme.Id,
            Field = RuleField.Domain,
            Match = MatchType.Equals,
            Pattern = "tickets.acme.example",
        });
        var covered = Tab("tickets.acme.example", "Zgłoszenie 43");
        var other = Tab("forum.example", "Forum");
        await host.FocusAsync(covered, At(9, 0), At(9, 20));
        await host.FocusAsync(other, At(9, 20), At(9, 30));

        // The pass the background job runs after new signals were stored.
        await host.Refresher.RefreshAsync();

        var view = await host.Triage.GetAsync();
        Assert.Equal((await host.SignalAsync(other)).Id, Assert.Single(view.Unknown).SignalId);
        Assert.Empty(view.Unassigned);
        var signal = await host.SignalAsync(covered);
        Assert.Equal(PrivacyClass.Business, signal.Privacy);
        Assert.Equal(acme.Id, (await host.UnscopedAsync(signal.Id))!.TopicId);

        // Seen again by the capture loop as Unknown: the decision stays.
        await host.FocusAsync(covered, At(11, 0), At(11, 5));
        await host.Refresher.RefreshAsync();
        Assert.Equal(PrivacyClass.Business, (await host.SignalAsync(covered)).Privacy);
    }

    [Fact]
    public async Task Only_a_hit_of_an_enabled_topic_rule_takes_a_signal_out_of_the_queue()
    {
        await using var host = await CreateAsync();
        var acme = await host.TopicAsync("acme");
        var rule = await host.Rules.CreateAsync(new Rule
        {
            Action = RuleAction.AssignTopic,
            TopicId = acme.Id,
            Field = RuleField.Text,
            Match = MatchType.Contains,
            Pattern = "acme",
            Enabled = false,
        });
        var waiting = Window("notes", "Oferta acme", PrivacyClass.Unknown);
        var ignored = Window("solitaire", "Pasjans acme", PrivacyClass.Ignored);
        await host.FocusAsync(waiting, At(9, 0), At(9, 10));
        await host.FocusAsync(ignored, At(9, 10), At(9, 20));

        await host.Refresher.RefreshAsync();

        Assert.Equal(PrivacyClass.Unknown, (await host.SignalAsync(waiting)).Privacy);
        Assert.Single((await host.Triage.GetAsync()).Unknown);

        await host.Rules.UpdateAsync(rule with { Enabled = true });
        await host.Refresher.RefreshAsync();

        Assert.Equal(PrivacyClass.Business, (await host.SignalAsync(waiting)).Privacy);
        Assert.Empty((await host.Triage.GetAsync()).Unknown);
        // A rule never overrides the decision to ignore a signal.
        Assert.Equal(PrivacyClass.Ignored, (await host.SignalAsync(ignored)).Privacy);
        Assert.Equal(Disposition.Ignored, (await host.UnscopedAsync((await host.SignalAsync(ignored)).Id))!.Disposition);
    }

    [Fact]
    public async Task A_tab_shows_where_it_is_and_a_topic_rule_on_the_address_takes_its_pages_out_of_the_queue()
    {
        await using var host = await CreateAsync();
        var acme = await host.TopicAsync("acme");
        static NormalizedSignal Page(string address, string title) => Tab("code.acme.example", title) with
        {
            Identity = new SignalKey(SignalSource.BrowserTab, "browser", $"{address} | {title}".ToLowerInvariant()),
            Attributes = new Dictionary<string, string> { [AttrKeys.Domain] = "code.acme.example", [AttrKeys.Path] = address },
        };
        var billing = Page("code.acme.example/acme/billing/actions/", "All workflows");
        var billingRun = Page("code.acme.example/acme/billing/actions/runs/{id}/", "Build");
        var portal = Page("code.acme.example/acme/portal/actions/", "All workflows");
        var start = Tab("code.acme.example", "Start");
        await host.FocusAsync(billing, At(9, 0), At(9, 10));
        await host.FocusAsync(billingRun, At(9, 10), At(9, 20));
        await host.FocusAsync(portal, At(9, 20), At(9, 30));
        await host.FocusAsync(start, At(9, 30), At(9, 40));

        var before = (await host.Triage.GetAsync()).Unknown.ToDictionary(s => s.SignalId, s => s.Address);
        Assert.Equal("code.acme.example/acme/billing/actions", before[(await host.SignalAsync(billing)).Id]);
        Assert.Equal("code.acme.example/acme/billing/actions/runs/{id}", before[(await host.SignalAsync(billingRun)).Id]);
        Assert.Equal("code.acme.example/acme/portal/actions", before[(await host.SignalAsync(portal)).Id]);
        Assert.Equal("code.acme.example", before[(await host.SignalAsync(start)).Id]);

        await host.Rules.CreateAsync(new Rule
        {
            Action = RuleAction.AssignTopic,
            TopicId = acme.Id,
            Field = RuleField.Path,
            Match = MatchType.Prefix,
            Pattern = "code.acme.example/acme/billing/",
        });
        await host.Refresher.RefreshAsync();

        var after = (await host.Triage.GetAsync()).Unknown.Select(s => s.SignalId).Order().ToList();
        Assert.Equal(new[] { (await host.SignalAsync(portal)).Id, (await host.SignalAsync(start)).Id }.Order(), after);
        Assert.Equal(acme.Id, (await host.UnscopedAsync((await host.SignalAsync(billingRun)).Id))!.TopicId);
    }

    [Fact]
    public async Task Group_assignment_without_rule_only_labels()
    {
        await using var host = await CreateAsync();
        var globex = await host.TopicAsync("globex");
        var a = Ssh("db.globex.test") with { Identity = new SignalKey(SignalSource.Ssh, "putty", "a@db.globex.test") };
        var b = Ssh("db.globex.test") with { Identity = new SignalKey(SignalSource.Ssh, "putty", "b@db.globex.test") };
        await host.FocusAsync(a, At(9, 0), At(9, 20));
        await host.FocusAsync(b, At(9, 20), At(9, 30));
        await host.Refresher.RefreshAsync();
        var group = Assert.Single((await host.Triage.GetAsync()).Groups);

        await host.Triage.AssignGroupAsync(group.Field, group.Value, group.SignalIds, globex.Id, null, createRule: false);

        Assert.Empty(await host.Rules.GetAllAsync());
        Assert.Equal(globex.Id, (await host.UnscopedAsync((await host.SignalAsync(a)).Id))!.TopicId);
        Assert.Equal(globex.Id, (await host.UnscopedAsync((await host.SignalAsync(b)).Id))!.TopicId);
        var view = await host.Triage.GetAsync();
        Assert.Empty(view.Groups);
        Assert.Empty(view.Unassigned);
    }

    [Fact]
    public async Task Group_rule_shapes_follow_the_field()
    {
        Assert.Equal((RuleField.Path, MatchType.Prefix), Shape(TriageService.GroupRule(AttrKeys.Path, @"\\fs01\acme\", 1)));
        Assert.Equal((RuleField.Text, MatchType.Contains), Shape(TriageService.GroupRule("token", "kalibracja", 1)));
        Assert.Equal((RuleField.Domain, MatchType.Equals), Shape(TriageService.GroupRule(AttrKeys.Domain, "acme.example", 1)));
        Assert.Null(TriageService.GroupRule("ext", "xlsx", 1));
        await Task.CompletedTask;

        static (RuleField, MatchType) Shape(Rule? r) => (r!.Field, r.Match);
    }

    [Fact]
    public async Task Single_assignment_requires_a_business_signal_and_rejects_placeholders()
    {
        await using var host = await CreateAsync();
        var acme = await host.TopicAsync("acme");
        var unknown = Tab("x.example", "X");
        await host.FocusAsync(unknown, At(9, 0), At(9, 5));
        var signal = await host.SignalAsync(unknown);

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Triage.AssignAsync(signal.Id, acme.Id, null));

        await host.Triage.MarkPrivateAsync(signal.Id, createRule: false);
        var placeholder = (await host.Tracking.GetAllSignalsAsync()).Single(s => s.Identity.IsPlaceholder);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Triage.AssignAsync(placeholder.Id, acme.Id, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Triage.MarkWorkAsync(placeholder.Id, acme.Id, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Triage.MarkPrivateAsync(placeholder.Id, true));
        Assert.Empty(await host.Labels.GetAllAsync());
    }

    /// <summary>Searches the main database file and its WAL (and shared-memory index) for the UTF-8 and UTF-16 bytes of the text.</summary>
    private static void AssertNotInDatabaseFiles(string databasePath, string text)
    {
        SqliteConnection.ClearAllPools();
        var needles = new[] { Encoding.UTF8.GetBytes(text), Encoding.Unicode.GetBytes(text) };
        foreach (var file in new[] { databasePath, databasePath + "-wal", databasePath + "-shm", databasePath + "-journal" })
        {
            if (!File.Exists(file))
            {
                continue;
            }

            byte[] bytes;
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var copy = new MemoryStream())
            {
                stream.CopyTo(copy);
                bytes = copy.ToArray();
            }

            foreach (var needle in needles)
            {
                Assert.True(bytes.AsSpan().IndexOf(needle) < 0, $"The scrubbed text still occurs in {Path.GetFileName(file)}.");
            }
        }
    }
}

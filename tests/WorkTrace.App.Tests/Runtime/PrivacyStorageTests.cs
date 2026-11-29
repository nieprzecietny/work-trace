using Microsoft.Extensions.DependencyInjection;
using WorkTrace.App.Services;
using WorkTrace.Core.Model;
using WorkTrace.Core.Privacy;

namespace WorkTrace.App.Tests.Runtime;

/// <summary>Byte-level checks on the database files: content that must not be stored never reaches them.</summary>
public sealed class PrivacyStorageTests
{
    [Fact]
    public async Task Secrets_in_title_and_command_line_never_reach_the_database_files()
    {
        const string marker = "WTSECRET-91c4f";
        var terminal = new RawSignal
        {
            Source = SignalSource.TerminalTab,
            Process = "windowsterminal",
            Title = $"psql --password={marker} -h db01.acme.example acme_crm",
            WindowHandle = 7,
            Attributes = new Dictionary<string, string>
            {
                [AttrKeys.CommandLine] = $"\"C:\\Tools\\psql.exe\" --password={marker} -h db01.acme.example acme_crm",
            },
        };
        var window = RuntimeHarness.Window(8, "cmd", $"mysql -u admin -p{marker} globex");
        using var h = new RuntimeHarness(new FakeCollector("terminal", () => [terminal]), new FakeCollector("windows", () => [window]));
        h.Probe.Foreground = 7;

        await h.StepsAsync(3);
        h.Probe.Foreground = 8;
        await h.StepsAsync(3);
        await h.Engine.StopAsync();

        var signals = await h.App.Tracking.GetAllSignalsAsync();
        Assert.Equal(2, signals.Count);
        Assert.All(signals, s => Assert.DoesNotContain(marker, s.DisplayName, StringComparison.Ordinal));
        Assert.All(signals, s => Assert.False(s.Attributes.ContainsKey(AttrKeys.CommandLine)));
        Assert.False(h.DatabaseFilesContain(marker));
    }

    [Fact]
    public async Task Mark_private_rule_mid_run_and_scrub_remove_the_text_from_the_files()
    {
        const string marker = "WTMARKER-diary";
        var diary = RuntimeHarness.Window(3, "notepad", $"{marker}.txt - Notatnik");
        using var h = new RuntimeHarness(new FakeCollector("windows", () => [diary]));
        h.Probe.Foreground = 3;
        await h.StepsAsync(3);
        var original = (await h.App.Tracking.GetAllSignalsAsync()).Single();
        Assert.Contains(marker, original.DisplayName, StringComparison.Ordinal);
        Assert.True(h.DatabaseFilesContain(marker));

        // The user marks it private: the signal is scrubbed while the tracker still has its spans open, and a
        // MarkPrivate rule keeps it from coming back.
        await h.App.Tracking.ScrubSignalAsync(original.Id);
        await h.App.Rules.CreateAsync(new Rule
        {
            Action = RuleAction.MarkPrivate,
            Field = RuleField.Text,
            Match = MatchType.Contains,
            Pattern = "diary",
        });
        await h.App.Control.NotifyChangedAsync(AppChange.Data);

        var delta = await h.StepAsync(); // stops the scrubbed identity (a no-op for the store) and starts the placeholder
        Assert.Contains(delta.Stopped, s => s.Identity == original.Identity);
        Assert.All(delta.Started, s => Assert.True(s.Signal.Identity.IsPlaceholder));
        await h.StepsAsync(2);
        await h.Engine.StopAsync();

        var signals = await h.App.Tracking.GetAllSignalsAsync();
        var placeholder = Assert.Single(signals);
        Assert.Equal(SignalKey.PrivatePlaceholder(SignalSource.Window), placeholder.Identity);
        var spans = await h.AllSpansAsync();
        Assert.All(spans, s => Assert.Equal(placeholder.Id, s.SignalId));
        Assert.Equal(h.Clock.UtcNow, spans.Max(s => s.EndUtc));
        Assert.False(h.DatabaseFilesContain(marker));
        Assert.False(h.DatabaseFilesContain("WTMARKER"));
    }

    [Fact]
    public async Task Users_business_decision_survives_later_ticks_of_an_unknown_signal()
    {
        var notes = RuntimeHarness.Window(1, "notepad", "acme-offer.txt - Notatnik");
        var other = RuntimeHarness.Window(2, "kicad", "globex-board.kicad_pro - KiCad");
        using var h = new RuntimeHarness(new FakeCollector("windows", () => [notes, other]));
        h.Probe.Foreground = 1;
        await h.StepsAsync(2);
        var signal = (await h.App.Tracking.GetAllSignalsAsync()).Single(s => s.Identity.Process == "notepad");
        Assert.Equal(PrivacyClass.Unknown, signal.Privacy);

        await h.App.Tracking.SetPrivacyAsync(signal.Id, PrivacyClass.Business);
        for (var i = 0; i < 3; i++)
        {
            // Focus leaves and comes back: the tracker starts new spans and the store upserts the Unknown signal.
            h.Probe.Foreground = 2;
            await h.StepAsync();
            h.Probe.Foreground = 1;
            await h.StepAsync();
        }

        Assert.Equal(PrivacyClass.Business, (await h.App.Tracking.FindSignalAsync(signal.Id))!.Privacy);
        Assert.True((await h.AllSpansAsync()).Count(s => s.SignalId == signal.Id && s.Kind == SpanKind.Focused) >= 3);
    }

    [Fact]
    public async Task Builtin_rules_are_seeded_once_in_order_and_deleted_ones_stay_deleted()
    {
        using var app = new TestApp(RuntimeHarness.T0);
        var maintenance = app.Services.GetRequiredService<WorkTrace.App.Runtime.DatabaseMaintenance>();

        Assert.Equal(BuiltinRules.All.Count, await maintenance.SeedBuiltinRulesAsync(app.Rules));
        var rules = await app.Rules.GetAllAsync();
        Assert.Equal(BuiltinRules.All.Select(r => (r.Action, r.Pattern)), rules.Select(r => (r.Action, r.Pattern)));
        Assert.All(rules, r => Assert.Equal(RuleOrigin.Builtin, r.Origin));

        var deleted = rules.First(r => r.Pattern == "mbank.pl");
        await app.Rules.DeleteAsync(deleted.Id);
        var disabled = rules.First(r => r.Pattern == "putty");
        await app.Rules.UpdateAsync(disabled with { Enabled = false });

        Assert.Equal(0, await maintenance.SeedBuiltinRulesAsync(app.Rules));
        var after = await app.Rules.GetAllAsync();
        Assert.Equal(BuiltinRules.All.Count - 1, after.Count);
        Assert.DoesNotContain(after, r => r.Pattern == "mbank.pl");
        Assert.False(after.Single(r => r.Pattern == "putty").Enabled);
    }

    [Fact]
    public async Task Interrupted_seeding_resumes_without_duplicates()
    {
        using var app = new TestApp(RuntimeHarness.T0);
        var maintenance = app.Services.GetRequiredService<WorkTrace.App.Runtime.DatabaseMaintenance>();
        foreach (var rule in BuiltinRules.All.Take(10))
        {
            await app.Rules.CreateAsync(rule);
        }

        Assert.Equal(BuiltinRules.All.Count - 10, await maintenance.SeedBuiltinRulesAsync(app.Rules));
        Assert.Equal(BuiltinRules.All.Count, (await app.Rules.GetAllAsync()).Count);
    }

    [Fact]
    public async Task A_database_seeded_with_an_older_list_gets_only_the_entries_added_since()
    {
        using var app = new TestApp(RuntimeHarness.T0);
        var maintenance = app.Services.GetRequiredService<WorkTrace.App.Runtime.DatabaseMaintenance>();
        var added = BuiltinRules.AddedAfter(1);
        Assert.NotEmpty(added);

        // The state an installation of the first version is in: its rules, minus one the user deleted.
        foreach (var rule in BuiltinRules.All.Except(added))
        {
            await app.Rules.CreateAsync(rule);
        }

        var deleted = (await app.Rules.GetAllAsync()).First(r => r.Pattern == "mbank.pl");
        await app.Rules.DeleteAsync(deleted.Id);
        maintenance.WriteSetting(WorkTrace.App.Runtime.DatabaseMaintenance.BuiltinSeededKey, "1");

        Assert.Equal(added.Count, await maintenance.SeedBuiltinRulesAsync(app.Rules));

        var after = await app.Rules.GetAllAsync();
        Assert.Contains(after, r => r.Pattern == "netflix.com" && r.Action == RuleAction.MarkPrivate && r.Origin == RuleOrigin.Builtin);
        Assert.Contains(after, r => r.Pattern == "spotify" && r.Field == RuleField.Process && r.Action == RuleAction.MarkPrivate);
        Assert.DoesNotContain(after, r => r.Pattern == "mbank.pl");
        Assert.Equal(BuiltinRules.Version, maintenance.SeededVersion());
        Assert.Equal(0, await maintenance.SeedBuiltinRulesAsync(app.Rules));
    }

    [Fact]
    public async Task A_rule_the_user_already_made_for_a_new_builtin_entry_is_left_alone()
    {
        using var app = new TestApp(RuntimeHarness.T0);
        var maintenance = app.Services.GetRequiredService<WorkTrace.App.Runtime.DatabaseMaintenance>();
        maintenance.WriteSetting(WorkTrace.App.Runtime.DatabaseMaintenance.BuiltinSeededKey, "1");
        var topic = await app.TopicAsync("acme");
        await app.Rules.CreateAsync(new Rule
        {
            Action = RuleAction.AssignTopic,
            TopicId = topic.Id,
            Field = RuleField.Domain,
            Match = MatchType.Suffix,
            Pattern = "twitch.tv",
            Priority = 100,
            Origin = RuleOrigin.Manual,
            Enabled = true,
        });

        await maintenance.SeedBuiltinRulesAsync(app.Rules);

        var twitch = Assert.Single(await app.Rules.GetAllAsync(), r => r.Pattern == "twitch.tv");
        Assert.Equal(RuleAction.AssignTopic, twitch.Action);
    }
}

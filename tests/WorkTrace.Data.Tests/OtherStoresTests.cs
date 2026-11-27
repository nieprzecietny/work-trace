using WorkTrace.Core.Model;
using MatchType = WorkTrace.Core.Model.MatchType;

namespace WorkTrace.Data.Tests;

public sealed class OtherStoresTests : DbTestBase
{
    private async Task<long> NewSignal(string key)
    {
        await Apply(T(0), started: [Start(Sig(key), SpanKind.Present, T(0))]);
        return (await SignalByKey(key)).Id;
    }

    [Fact]
    public async Task Topic_round_trip_and_tree()
    {
        var client = await Topics.CreateAsync(new Topic { Name = "acme", Code = "AC-1", DecayMinutes = 30, Color = "#ff0000", Notes = "client", Billable = false });
        Assert.True(client.Id > 0);
        Assert.NotEqual(default, client.CreatedUtc);
        var project = await NewTopic("acme-portal", client.Id);

        Assert.Equal(client, await Topics.FindAsync(client.Id));
        await Topics.UpdateAsync(client with { Name = "acme corp", Archived = true, DecayMinutes = null });
        var updated = (await Topics.FindAsync(client.Id))!;
        Assert.Equal(("acme corp", true, (int?)null, false), (updated.Name, updated.Archived, updated.DecayMinutes, updated.Billable));
        Assert.Equal(client.CreatedUtc, updated.CreatedUtc);
        Assert.Equal(2, (await Topics.GetAllAsync()).Count);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Topics.UpdateAsync(updated with { ParentId = project.Id }));
        Assert.Null(await Topics.FindAsync(999));
    }

    [Fact]
    public async Task Topic_delete_guard()
    {
        var parent = await NewTopic("acme");
        var child = await NewTopic("acme-task", parent.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Topics.DeleteAsync(parent.Id));

        var signalId = await NewSignal("acme-doc");
        var labelled = await NewTopic("labelled");
        await Labels.CreateAsync(new Label { SignalId = signalId, TopicId = labelled.Id });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Topics.DeleteAsync(labelled.Id));

        var ruled = await NewTopic("ruled");
        await Rules.CreateAsync(new Rule { Action = RuleAction.AssignTopic, TopicId = ruled.Id, Field = RuleField.Host, Match = MatchType.Equals, Pattern = "h.acme.test" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Topics.DeleteAsync(ruled.Id));

        var pinned = await NewTopic("pinned");
        await Pins.StartAsync(pinned.Id, null, T(0));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Topics.DeleteAsync(pinned.Id));

        var manual = await NewTopic("manual");
        await Manual.CreateAsync(new ManualEntry { TopicId = manual.Id, StartUtc = T(0), EndUtc = T(60) });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Topics.DeleteAsync(manual.Id));

        var suggested = await NewTopic("suggested");
        await Suggestions.AddIfNewAsync(new Suggestion { Kind = SuggestionKind.AssignSignal, TopicId = suggested.Id, SignalId = signalId, DedupKey = "assign:s" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Topics.DeleteAsync(suggested.Id));

        // Only derived assignments reference it: deletable.
        var free = await NewTopic("free");
        await Assignments.ReplaceAllAsync([new Assignment { SignalId = signalId, Disposition = Disposition.Topic, TopicId = free.Id, Method = AssignmentMethod.Model, Confidence = 0.9 }]);
        await Topics.DeleteAsync(free.Id);
        Assert.Null(await Topics.FindAsync(free.Id));
        Assert.Empty(await Assignments.GetAllAsync());

        await Topics.DeleteAsync(child.Id);
        await Topics.DeleteAsync(parent.Id);
        Assert.Null(await Topics.FindAsync(parent.Id));
    }

    [Fact]
    public async Task Rules_are_ordered_by_priority_then_id_and_round_trip()
    {
        var topic = await NewTopic("acme");
        var r1 = await Rules.CreateAsync(new Rule { Action = RuleAction.AssignTopic, TopicId = topic.Id, Field = RuleField.Domain, Match = MatchType.Suffix, Pattern = ".acme.test", Priority = 50 });
        var r2 = await Rules.CreateAsync(new Rule { Action = RuleAction.MarkPrivate, Source = SignalSource.BrowserTab, Field = RuleField.Domain, Match = MatchType.Equals, Pattern = "hobby.example", Priority = 10, Origin = RuleOrigin.Builtin });
        var r3 = await Rules.CreateAsync(new Rule { Action = RuleAction.Ignore, Field = RuleField.Process, Match = MatchType.Regex, Pattern = "^game", Priority = 50, Enabled = false, Note = "n" });

        var all = await Rules.GetAllAsync();
        Assert.Equal([r2.Id, r1.Id, r3.Id], all.Select(r => r.Id));
        Assert.Equal(r2, all[0]);
        Assert.Equal(r3, all[2]);

        await Rules.UpdateAsync(r3 with { Priority = 1, Enabled = true, Source = SignalSource.Window });
        Assert.Equal(r3.Id, (await Rules.GetAllAsync())[0].Id);
        Assert.Equal(SignalSource.Window, (await Rules.GetAllAsync())[0].Source);

        await Rules.DeleteAsync(r1.Id);
        Assert.Equal(2, (await Rules.GetAllAsync()).Count);
    }

    [Fact]
    public async Task Unscoped_label_replaces_previous_unscoped_but_keeps_scoped()
    {
        var signalId = await NewSignal("acme-doc");
        var other = await NewSignal("globex-doc");
        var t1 = await NewTopic("acme");
        var t2 = await NewTopic("globex");

        var first = await Labels.CreateAsync(new Label { SignalId = signalId, TopicId = t1.Id, Note = "first" });
        var scoped = await Labels.CreateAsync(new Label { SignalId = signalId, TopicId = t2.Id, FromUtc = T(0), ToUtc = T(3600) });
        var otherLabel = await Labels.CreateAsync(new Label { SignalId = other, TopicId = t1.Id });
        var second = await Labels.CreateAsync(new Label { SignalId = signalId, TopicId = t2.Id, Note = "second" });

        var labels = await Labels.GetForSignalAsync(signalId);
        Assert.Equal([scoped.Id, second.Id], labels.Select(l => l.Id));
        Assert.Equal(scoped, labels[0]);
        Assert.Equal("second", labels[1].Note);
        Assert.DoesNotContain(labels, l => l.Id == first.Id);
        Assert.Equal(3, (await Labels.GetAllAsync()).Count);
        Assert.Contains(await Labels.GetAllAsync(), l => l.Id == otherLabel.Id);

        await Labels.DeleteAsync(scoped.Id);
        Assert.Single(await Labels.GetForSignalAsync(signalId));
    }

    [Fact]
    public async Task Assignments_replace_all_and_skip_vanished_signals()
    {
        var s1 = await NewSignal("acme-1");
        var s2 = await NewSignal("acme-2");
        var topic = await NewTopic("acme");

        await Assignments.ReplaceAllAsync(
        [
            new Assignment { SignalId = s1, Disposition = Disposition.Topic, TopicId = topic.Id, Method = AssignmentMethod.Rule, RuleId = 7 },
            new Assignment { SignalId = s1, Disposition = Disposition.Topic, TopicId = topic.Id, Method = AssignmentMethod.Label, FromUtc = T(0), ToUtc = T(60) },
            new Assignment { SignalId = s2, Disposition = Disposition.Ignored, Method = AssignmentMethod.None },
            new Assignment { SignalId = 999_999, Disposition = Disposition.Unassigned },
        ]);
        var all = await Assignments.GetAllAsync();
        Assert.Equal(3, all.Count);
        Assert.Equal(7, all[0].RuleId);
        Assert.True(all[1].IsScoped);
        Assert.Equal(T(60), all[1].ToUtc);

        await Assignments.ReplaceAllAsync([new Assignment { SignalId = s2, Disposition = Disposition.Private, Confidence = 1 }]);
        Assert.Equal(Disposition.Private, Assert.Single(await Assignments.GetAllAsync()).Disposition);
    }

    [Fact]
    public async Task Suggestion_dedup_across_statuses()
    {
        var signalId = await NewSignal("acme-doc");
        var topic = await NewTopic("acme");
        var key = $"assign:{signalId}:{topic.Id}";
        var suggestion = new Suggestion
        {
            Kind = SuggestionKind.AssignSignal, SignalId = signalId, TopicId = topic.Id, Confidence = 0.6, Evidence = "podobne", DedupKey = key,
        };

        Assert.True(await Suggestions.AddIfNewAsync(suggestion));
        Assert.False(await Suggestions.AddIfNewAsync(suggestion with { Confidence = 0.7 }));
        var stored = Assert.Single(await Suggestions.GetAsync(SuggestionStatus.Pending));
        Assert.Equal(0.6, stored.Confidence);
        Assert.Equal("podobne", stored.Evidence);

        await Suggestions.SetStatusAsync(stored.Id, SuggestionStatus.Rejected);
        Assert.False(await Suggestions.AddIfNewAsync(suggestion));
        Assert.Empty(await Suggestions.GetAsync(SuggestionStatus.Pending));
        Assert.Equal(SuggestionStatus.Rejected, (await Suggestions.FindAsync(stored.Id))!.Status);

        await Suggestions.SetStatusAsync(stored.Id, SuggestionStatus.Accepted);
        Assert.False(await Suggestions.AddIfNewAsync(suggestion));
        Assert.Single(await Suggestions.GetAsync(SuggestionStatus.Accepted));

        var payload = SuggestionPayload.Serialize(new AssignGroupPayload("domain", "acme.test", [signalId], 120));
        Assert.True(await Suggestions.AddIfNewAsync(new Suggestion { Kind = SuggestionKind.AssignGroup, PayloadJson = payload, DedupKey = "group:domain:acme.test" }));
        Assert.Equal(payload, (await Suggestions.GetAsync(SuggestionStatus.Pending)).Single().PayloadJson);
    }

    [Fact]
    public async Task Pin_start_is_idempotent_per_topic()
    {
        var t1 = await NewTopic("acme");
        var t2 = await NewTopic("globex");

        var p1 = await Pins.StartAsync(t1.Id, "waiting for build", T(0));
        var again = await Pins.StartAsync(t1.Id, "other note", T(100));
        Assert.Equal(p1, again);
        var p2 = await Pins.StartAsync(t2.Id, null, T(50));
        Assert.NotEqual(p1.Id, p2.Id);
        Assert.Equal(2, (await Pins.GetActiveAsync()).Count);

        await Pins.StopAsync(p1.Id, T(200));
        await Pins.StopAsync(p1.Id, T(300)); // already stopped: unchanged
        Assert.Single(await Pins.GetActiveAsync());

        var p3 = await Pins.StartAsync(t1.Id, null, T(400));
        Assert.NotEqual(p1.Id, p3.Id);

        var overlapping = await Pins.GetAsync(T(150), T(250));
        Assert.Equal([p1.Id, p2.Id], overlapping.Select(p => p.Id));
        Assert.Equal(T(200), overlapping[0].EndUtc);
        Assert.Equal([p2.Id, p3.Id], (await Pins.GetAsync(T(10_000), T(20_000))).Select(p => p.Id));
        Assert.Empty(await Pins.GetAsync(T(-100), T(0)));
    }

    [Fact]
    public async Task Single_running_manual_entry()
    {
        var topic = await NewTopic("acme");
        var running = await Manual.CreateAsync(new ManualEntry { TopicId = topic.Id, StartUtc = T(0), Activity = "lutowanie", Origin = ManualEntryOrigin.Timer });
        Assert.True(running.Id > 0);
        Assert.Equal(running, await Manual.GetRunningAsync());

        await Assert.ThrowsAsync<InvalidOperationException>(() => Manual.CreateAsync(new ManualEntry { TopicId = topic.Id, StartUtc = T(10) }));

        // Closed entries can be added while one runs; a break has no topic.
        var retro = await Manual.CreateAsync(new ManualEntry { TopicId = null, StartUtc = T(-600), EndUtc = T(-300), Note = "przerwa", Origin = ManualEntryOrigin.Gap });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Manual.UpdateAsync(retro with { EndUtc = null }));

        // Updating the running entry itself is fine.
        await Manual.UpdateAsync(running with { Note = "n" });
        await Manual.UpdateAsync(running with { EndUtc = T(3600) });
        Assert.Null(await Manual.GetRunningAsync());

        var next = await Manual.CreateAsync(new ManualEntry { TopicId = topic.Id, StartUtc = T(4000) });
        Assert.Equal(next.Id, (await Manual.GetRunningAsync())!.Id);

        Assert.Equal([retro.Id, running.Id], (await Manual.GetAsync(T(-400), T(100))).Select(e => e.Id));
        Assert.Equal([next.Id], (await Manual.GetAsync(T(100_000), T(200_000))).Select(e => e.Id));
        var loaded = (await Manual.GetAsync(T(-1000), T(0))).Single();
        Assert.Equal(retro, loaded);

        await Manual.DeleteAsync(retro.Id);
        Assert.Equal(2, (await Manual.GetAsync(T(-10_000), T(10_000))).Count);
    }

    [Fact]
    public async Task Settings_defaults_and_round_trip()
    {
        var defaults = await Settings.GetAsync();
        Assert.Equal(new TrackerSettings().DecayMinutes, defaults.DecayMinutes);
        Assert.Equal(new TrackerSettings().Activities, defaults.Activities);

        var custom = new TrackerSettings
        {
            ForegroundWeight = 0.6,
            DecayMinutes = 25,
            DefaultMode = AllocationMode.Equal,
            Activities = ["lutowanie", "telefon"],
            DisabledCollectors = ["rdp"],
            PrivateMode = true,
        };
        await Settings.SaveAsync(custom);
        await Settings.SaveAsync(custom with { DecayMinutes = 26 });

        var loaded = await Settings.GetAsync();
        Assert.Equal(0.6, loaded.ForegroundWeight);
        Assert.Equal(26, loaded.DecayMinutes);
        Assert.Equal(AllocationMode.Equal, loaded.DefaultMode);
        Assert.Equal(["lutowanie", "telefon"], loaded.Activities);
        Assert.Equal(["rdp"], loaded.DisabledCollectors);
        Assert.True(loaded.PrivateMode);
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM setting"));
    }

    [Theory]
    [InlineData("{\"DecayMinutes\": 40, \"SomeFutureSetting\": {\"x\": [1, 2]}}", 40)]
    [InlineData("{\"decayMinutes\": 41}", 41)]
    [InlineData("{}", 15)]
    [InlineData("{\"Activities\": null, \"DecayMinutes\": 42}", 42)]
    [InlineData("not json", 15)]
    [InlineData("{\"DecayMinutes\": \"abc\"}", 15)]
    public void Settings_tolerate_missing_unknown_and_broken_properties(string json, int expectedDecay)
    {
        var settings = SettingsStore.Deserialize(json);
        Assert.Equal(expectedDecay, settings.DecayMinutes);
        Assert.Equal(new TrackerSettings().ForegroundWeight, settings.ForegroundWeight);
        Assert.NotNull(settings.Activities);
        Assert.NotEmpty(settings.Activities);
        Assert.NotNull(settings.DisabledCollectors);
    }

    [Fact]
    public async Task Settings_load_document_with_unknown_properties_from_database()
    {
        Exec($"INSERT INTO setting (key, value) VALUES ('{SettingsStore.Key}', '{{\"MinGapMinutes\": 9, \"Removed\": true}}')");
        var loaded = await Settings.GetAsync();
        Assert.Equal(9, loaded.MinGapMinutes);
        Assert.Equal(new TrackerSettings().TickSeconds, loaded.TickSeconds);
    }
}

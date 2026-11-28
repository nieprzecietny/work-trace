using WorkTrace.App.Services;
using WorkTrace.App.Workbench;
using WorkTrace.Core.Model;
using static WorkTrace.App.Tests.Workbench.WorkbenchHost;

namespace WorkTrace.App.Tests.Workbench;

public sealed class CountersAndTopicsTests
{
    [Fact]
    public async Task Counters_count_unknown_signals_pending_suggestions_and_recent_gaps()
    {
        await using var host = await CreateAsync();
        var acme = await host.TopicAsync("acme");
        var t1 = Tab("a.example", "A");
        var t2 = Tab("b.example", "B");
        var work = Window("acmecad", "Projekt acme");
        await host.FocusAsync(t1, At(8, 0), At(8, 10));
        await host.FocusAsync(t2, At(8, 10), At(8, 20));
        await host.SnapAsync(At(9, 0), SessionState.Active, work);
        await host.SnapAsync(At(10, 0), SessionState.Locked, null, work);
        await host.SnapAsync(At(10, 30), SessionState.Active, work);
        await host.StopAsync(At(10, 30));
        // An older gap, eight days back, is outside the seven-day window.
        await host.SnapAsync(At(9, 0).AddDays(-8), SessionState.Active, work);
        await host.SnapAsync(At(10, 0).AddDays(-8), SessionState.Idle, null, work);
        await host.SnapAsync(At(11, 0).AddDays(-8), SessionState.Active, work);
        await host.StopAsync(At(11, 0).AddDays(-8));
        await host.Refresher.RefreshAsync();
        var signal = await host.SignalAsync(work);
        await host.Suggestions.AddIfNewAsync(new Suggestion
        {
            Kind = SuggestionKind.AssignSignal, SignalId = signal.Id, TopicId = acme.Id, Confidence = 0.6, DedupKey = "assign:x",
        });

        var counts = await host.Counters.GetAsync();

        Assert.Equal(new NavCounts(2, 1, 1), counts);

        await host.Triage.MarkPrivateAsync((await host.SignalAsync(t1)).Id, createRule: false);
        await host.Triage.AssignAsync(signal.Id, acme.Id, null);
        var gap = Assert.Single((await host.Gaps.GetAsync(Day, Day)).Gaps);
        await host.Gaps.AssignAsync(new GapAssignment(gap.StartUtc, gap.EndUtc, null));

        Assert.Equal(new NavCounts(1, 0, 0), await host.Counters.GetAsync());
    }

    [Fact]
    public async Task Topic_search_matches_every_word_of_the_full_path_and_skips_archived_topics()
    {
        await using var host = await CreateAsync();
        var acme = await host.TopicAsync("acme");
        var net = await host.TopicAsync("Modernizacja sieci", acme.Id);
        await host.TopicAsync("Konfiguracja VPN", net.Id);
        var old = await host.Topics.CreateAsync(new Topic { Name = "Stary projekt", ParentId = acme.Id, Archived = true });
        await host.Topics.CreateAsync(new Topic { Name = "Pod archiwum", ParentId = old.Id });
        await host.TopicAsync("globex");
        var tree = await host.Get<ITopicCatalog>().GetTreeAsync();

        Assert.Equal(["acme / Modernizacja sieci / Konfiguracja VPN"], TopicCatalog.Search(tree, "acme vpn").Select(o => o.Path).ToArray());
        Assert.Equal(4, TopicCatalog.Search(tree, "").Count);
        Assert.DoesNotContain(TopicCatalog.Search(tree, "archiwum"), o => o.Path.Contains("archiwum", StringComparison.Ordinal));
        Assert.Single(TopicCatalog.Search(tree, "stary", keep: old.Id));
        Assert.Equal(2, TopicCatalog.Search(tree, "", max: 2).Count);
    }

    [Fact]
    public async Task Quick_topic_creation_validates_and_notifies()
    {
        await using var host = await CreateAsync();
        var acme = await host.TopicAsync("acme");
        var catalog = host.Get<ITopicCatalog>();

        var created = await catalog.CreateAsync("  Kalibracja ", acme.Id);

        Assert.Equal("Kalibracja", created.Name);
        Assert.Equal(acme.Id, created.ParentId);
        Assert.Contains(AppChange.Data, host.Changes);
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.CreateAsync("kalibracja", acme.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.CreateAsync(" ", null));
    }
}

using Microsoft.Extensions.DependencyInjection;
using WorkTrace.App.Demo;
using WorkTrace.App.Reports;
using WorkTrace.App.Services;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests.Runtime;

public sealed class DemoSeederTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 14, 0, 0, TimeSpan.Zero); // a Friday

    [Fact]
    public async Task Demo_seeds_quickly_through_the_stores_and_every_page_has_data()
    {
        using var app = new TestApp(Now);

        var result = await DemoSeeder.SeedAsync(app.Services, Now, TestApp.Zone);

        Assert.True(result.Elapsed < TimeSpan.FromSeconds(10), $"seeding took {result.Elapsed}");
        var topics = await app.Topics.GetAllAsync();
        Assert.Contains(topics, t => t.Name == "acme" && t.ParentId is null);
        Assert.Contains(topics, t => t.Name == "globex");
        Assert.Contains(topics, t => t.Name == "initech");
        var tree = new TopicTree(topics);
        Assert.Contains(topics, t => tree.DepthOf(t.Id) == 2);

        var signals = await app.Tracking.GetAllSignalsAsync();
        Assert.Contains(signals, s => s.Privacy == PrivacyClass.Unknown);
        Assert.Contains(signals, s => s.Identity == SignalKey.PrivatePlaceholder(SignalSource.BrowserTab));
        Assert.All(signals.SelectMany(s => s.Attributes.Values),
            v => Assert.True(v.Contains(".example") || !v.Contains('.') || v.EndsWith(".xlsx"), v));

        var assignments = await app.Assignments.GetAllAsync();
        Assert.Contains(assignments, a => a.Method == AssignmentMethod.Label);
        Assert.Contains(assignments, a => a.Method == AssignmentMethod.Rule);
        Assert.Contains(assignments, a => a.IsScoped);
        Assert.Contains(assignments, a => a.Disposition == Disposition.Unassigned);
        Assert.Contains(await app.Rules.GetAllAsync(), r => r.Origin == RuleOrigin.Builtin);
        Assert.Contains(await app.Rules.GetAllAsync(), r => r.Action == RuleAction.AssignTopic);
        Assert.NotEmpty(await app.Pins.GetActiveAsync());
        Assert.Contains(await app.Manual.GetAsync(Now.AddDays(-14), Now), m => m.Activity == "lutowanie");
        Assert.True((await app.Suggestions.GetAsync(SuggestionStatus.Pending)).Count >= 2);

        var states = await app.Tracking.GetSessionStatesAsync(Now.AddDays(-14), Now);
        Assert.Contains(states, s => s.State == SessionState.Idle);
        Assert.Contains(states, s => s.State == SessionState.Locked);
        var spans = await app.Tracking.GetSpansAsync(Now.AddDays(-15), Now.AddDays(1));
        Assert.All(spans, s => Assert.True(s.EndUtc <= Now && s.StartUtc < s.EndUtc));

        var from = new DateOnly(2026, 11, 16);
        var to = new DateOnly(2026, 11, 27);
        var report = await app.Reports.BuildAsync(new ReportRequest(from, to, AllocationMode.Weighted, RoundingRule.None));
        Assert.True(report.TopicTotal > TimeSpan.FromHours(20), report.TopicTotal.ToString());
        Assert.True(report.OtherRows[0].Total > TimeSpan.Zero); // unassigned
        Assert.True(report.OtherRows[1].Total > TimeSpan.Zero); // private
        Assert.True(report.TopicRows.Single(r => r.Name == "globex").Manual > TimeSpan.Zero);

        var (fromUtc, toUtc) = app.Reports.RangeOf(from, to);
        var allocation = await app.Reports.AllocateAsync(fromUtc, toUtc);
        Assert.NotEmpty(allocation.Gaps);
        Assert.NotEmpty(allocation.Overlaps);
    }

    [Fact]
    public async Task Demo_environment_removes_leftovers_and_its_own_directory()
    {
        using var root = new TempDirectory();
        var stale = Path.Combine(root.Path, "999999-0123");
        Directory.CreateDirectory(stale);
        File.WriteAllText(Path.Combine(stale, "worktrace.db"), "x");

        var environment = new DemoEnvironment(root.Path);
        Assert.False(Directory.Exists(stale));
        Assert.True(Directory.Exists(environment.Paths.Directory));
        Assert.StartsWith(root.Path, environment.Paths.DatabasePath, StringComparison.OrdinalIgnoreCase);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new AppMode(true, true));
        services.AddWorkTraceDemo(environment);
        await using (var provider = services.BuildServiceProvider())
        {
            await provider.GetRequiredService<Core.Abstractions.IStorageInitializer>().InitializeAsync();
            Assert.Empty(provider.GetServices<Core.Abstractions.ICollector>());
        }

        environment.Dispose();
        Assert.False(Directory.Exists(environment.Paths.Directory));
    }
}

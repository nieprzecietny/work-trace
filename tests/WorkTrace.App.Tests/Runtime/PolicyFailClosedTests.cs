using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WorkTrace.App.Runtime;
using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests.Runtime;

/// <summary>
/// Without the gate rules the engine cannot tell a private page from a work page, so until they were loaded once
/// it must record placeholders only.
/// </summary>
public class PolicyFailClosedTests
{
    private const string Marker = "tajny-tytul-acme";

    [Fact]
    public async Task Until_the_gate_rules_load_only_placeholders_are_stored()
    {
        var collector = new FakeCollector("windows", () => [RuntimeHarness.Window(0x10, "kicad", $"{Marker}.kicad_pro - KiCad")]);
        using var harness = new RuntimeHarness(collector);
        var services = harness.App.Services;
        var rules = new FailingRuleStore(services.GetRequiredService<IRuleStore>()) { Fail = true };
        using var engine = new CaptureEngine(
            [collector],
            harness.Probe,
            harness.Monitor,
            services.GetRequiredService<ISignalNormalizer>(),
            harness.App.Tracking,
            rules,
            services.GetRequiredService<ISettingsStore>(),
            services.GetRequiredService<IAppControl>(),
            harness.Clock,
            NullLogger<CaptureEngine>.Instance);
        harness.Probe.Foreground = 0x10;

        for (var i = 0; i < 3; i++)
        {
            harness.Clock.Advance(TimeSpan.FromSeconds(2));
            await engine.RunCollectorsAsync();
            await engine.TickAsync();
        }

        var whileFailing = await harness.App.Tracking.GetAllSignalsAsync();
        Assert.NotEmpty(whileFailing);
        Assert.All(whileFailing, signal => Assert.Equal(SignalKey.PrivateKey, signal.Identity.Key));
        Assert.False(harness.DatabaseFilesContain(Marker));

        // Once the rules can be read the signal is recorded normally.
        rules.Fail = false;
        engine.InvalidatePolicy();
        for (var i = 0; i < 2; i++)
        {
            harness.Clock.Advance(TimeSpan.FromSeconds(2));
            await engine.RunCollectorsAsync();
            await engine.TickAsync();
        }

        var afterwards = await harness.App.Tracking.GetAllSignalsAsync();
        Assert.Contains(afterwards, signal => signal.DisplayName.Contains(Marker, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class FailingRuleStore(IRuleStore inner) : IRuleStore
    {
        public bool Fail { get; set; }

        public Task<IReadOnlyList<Rule>> GetAllAsync(CancellationToken ct = default) =>
            Fail ? throw new IOException("rule store unavailable") : inner.GetAllAsync(ct);

        public Task<Rule> CreateAsync(Rule rule, CancellationToken ct = default) => inner.CreateAsync(rule, ct);

        public Task UpdateAsync(Rule rule, CancellationToken ct = default) => inner.UpdateAsync(rule, ct);

        public Task DeleteAsync(long id, CancellationToken ct = default) => inner.DeleteAsync(id, ct);
    }
}

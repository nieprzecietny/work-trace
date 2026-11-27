using WorkTrace.Core.Model;

namespace WorkTrace.Data.Tests;

public sealed class ScrubExpireTests : DbTestBase
{
    private static readonly SignalKey PrivatePh = SignalKey.PrivatePlaceholder(SignalSource.BrowserTab);
    private static readonly SignalKey ExpiredPh = SignalKey.ExpiredPlaceholder(SignalSource.BrowserTab);

    private static NormalizedSignal Tab(string key, PrivacyClass privacy = PrivacyClass.Unknown) =>
        Sig(key, privacy, SignalSource.BrowserTab, "chrome", attributes: ("domain", key));

    [Fact]
    public async Task Scrub_moves_durations_to_private_placeholder_and_deletes_content_and_dependents()
    {
        var secret = Tab("hobby.example");
        await Apply(T(0), started: [Start(secret, SpanKind.Present, T(0)), Start(secret, SpanKind.Focused, T(0))]);
        await Apply(T(30), stopped: [Stop(secret, SpanKind.Focused, T(30)), Stop(secret, SpanKind.Present, T(30))]);

        var signal = await SignalByKey("hobby.example", "chrome", SignalSource.BrowserTab);
        var topic = await NewTopic("acme");
        await Labels.CreateAsync(new Label { SignalId = signal.Id, TopicId = topic.Id, Note = "secret note" });
        await Assignments.ReplaceAllAsync([new Assignment { SignalId = signal.Id, Disposition = Disposition.Topic, TopicId = topic.Id, Method = AssignmentMethod.Label }]);
        await Suggestions.AddIfNewAsync(new Suggestion { Kind = SuggestionKind.AssignSignal, SignalId = signal.Id, TopicId = topic.Id, DedupKey = $"assign:{signal.Id}:{topic.Id}" });

        await Tracking.ScrubSignalAsync(signal.Id);

        Assert.Null(await Tracking.FindSignalAsync(signal.Id));
        var placeholder = Assert.Single(await Tracking.GetAllSignalsAsync());
        Assert.Equal(PrivatePh, placeholder.Identity);
        Assert.Equal(PrivacyClass.Private, placeholder.Privacy);
        Assert.Equal("(prywatne)", placeholder.DisplayName);
        Assert.Empty(placeholder.Attributes);

        var spans = await AllSpans();
        Assert.Equal(2, spans.Count);
        Assert.All(spans, s => Assert.Equal(placeholder.Id, s.SignalId));
        Assert.All(spans, s => Assert.Equal(TimeSpan.FromSeconds(30), s.Duration));

        Assert.Empty(await Labels.GetAllAsync());
        Assert.Empty(await Assignments.GetAllAsync());
        Assert.Empty(await Suggestions.GetAsync(SuggestionStatus.Pending));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM signal WHERE display_name LIKE '%hobby%' OR attributes LIKE '%hobby%'"));
    }

    [Fact]
    public async Task Scrub_merges_overlaps_with_existing_placeholder_spans_and_keeps_one_open_span()
    {
        var privateTab = NormalizedSignal.PrivatePlaceholder(SignalSource.BrowserTab, 0, true);
        var a = Tab("hobby-a.example");
        var b = Tab("hobby-b.example");

        // Placeholder focused [0, 20) closed, then open from 40.
        await Apply(T(0), started: [Start(privateTab, SpanKind.Focused, T(0))]);
        await Apply(T(10), started: [Start(a, SpanKind.Focused, T(10)), Start(a, SpanKind.Present, T(10))]);
        await Apply(T(20), stopped: [Stop(privateTab, SpanKind.Focused, T(20))]);
        await Apply(T(30), stopped: [Stop(a, SpanKind.Focused, T(30))], started: [Start(b, SpanKind.Focused, T(30))]);
        await Apply(T(40), started: [Start(privateTab, SpanKind.Focused, T(40))]);
        await Apply(T(50));

        // a: focused [10, 30) overlaps placeholder [0, 20) -> merged into [0, 30); present [10, 50) open.
        // b: focused [30, 50) open, overlaps placeholder's open [40, 50) and touches [0, 30).
        var aId = (await SignalByKey("hobby-a.example", "chrome", SignalSource.BrowserTab)).Id;
        var bId = (await SignalByKey("hobby-b.example", "chrome", SignalSource.BrowserTab)).Id;
        await Tracking.ScrubSignalAsync(aId);
        await Tracking.ScrubSignalAsync(bId);

        var placeholder = Assert.Single(await Tracking.GetAllSignalsAsync());
        Assert.Equal(PrivatePh, placeholder.Identity);
        var focused = (await AllSpans()).Where(s => s.Kind == SpanKind.Focused).ToList();
        var merged = Assert.Single(focused);
        Assert.Equal((T(0), T(50)), (merged.StartUtc, merged.EndUtc));
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM span WHERE kind = 2 AND is_open = 1"));

        // The placeholder's own open span keeps running.
        await Apply(T(60));
        Assert.Equal(T(60), Assert.Single(await AllSpans(), s => s.Kind == SpanKind.Focused).EndUtc);

        // Moved spans of the scrubbed signal stop accruing (nothing would ever stop them).
        var present = Assert.Single(await AllSpans(), s => s.Kind == SpanKind.Present);
        Assert.Equal((T(10), T(50)), (present.StartUtc, present.EndUtc));

        // The tracker later stops the old identity: no-op; it starts the placeholder: keeps the open one.
        await Apply(T(62), stopped: [Stop(a, SpanKind.Present, T(62))], started: [Start(privateTab, SpanKind.Focused, T(62))]);
        Assert.Single(await AllSpans(), s => s.Kind == SpanKind.Focused);
    }

    [Fact]
    public async Task Scrub_keeps_separate_non_overlapping_spans()
    {
        var a = Tab("hobby.example");
        await Apply(T(0), started: [Start(a, SpanKind.Focused, T(0))]);
        await Apply(T(10), stopped: [Stop(a, SpanKind.Focused, T(10))]);
        await Apply(T(100), started: [Start(a, SpanKind.Focused, T(100))]);
        await Apply(T(110), stopped: [Stop(a, SpanKind.Focused, T(110))]);

        await Tracking.ScrubSignalAsync((await SignalByKey("hobby.example", "chrome", SignalSource.BrowserTab)).Id);

        var spans = await AllSpans();
        Assert.Equal(2, spans.Count);
        Assert.Equal(TimeSpan.FromSeconds(20), spans.Aggregate(TimeSpan.Zero, (t, s) => t + s.Duration));
    }

    [Fact]
    public async Task Placeholders_are_never_scrubbed_or_expired()
    {
        var privateTab = NormalizedSignal.PrivatePlaceholder(SignalSource.BrowserTab, 0, true);
        await Apply(T(0), started: [Start(privateTab, SpanKind.Present, T(0))]);
        await Apply(T(10), stopped: [Stop(privateTab, SpanKind.Present, T(10))]);
        var ph = Assert.Single(await Tracking.GetAllSignalsAsync());

        await Tracking.ScrubSignalAsync(ph.Id);
        Assert.NotNull(await Tracking.FindSignalAsync(ph.Id));

        // Even if a placeholder somehow had Unknown privacy, retention leaves it alone.
        Exec($"UPDATE signal SET privacy = 0 WHERE id = {ph.Id}");
        Assert.Equal(0, await Tracking.ExpireUnknownAsync(T(1000)));
        Assert.NotNull(await Tracking.FindSignalAsync(ph.Id));

        await Tracking.ScrubSignalAsync(123_456); // missing: no-op
    }

    [Fact]
    public async Task ExpireUnknown_collapses_only_old_unknown_signals_into_expired_placeholder()
    {
        var oldUnknown1 = Tab("old-1.example");
        var oldUnknown2 = Tab("old-2.example");
        var oldBusiness = Tab("acme.test", PrivacyClass.Business);
        var recentUnknown = Tab("recent.example");

        await Apply(T(0), started:
        [
            Start(oldUnknown1, SpanKind.Focused, T(0)), Start(oldUnknown1, SpanKind.Present, T(0)),
            Start(oldUnknown2, SpanKind.Focused, T(5)), Start(oldBusiness, SpanKind.Present, T(0)),
        ]);
        await Apply(T(20), stopped:
        [
            Stop(oldUnknown1, SpanKind.Focused, T(20)), Stop(oldUnknown1, SpanKind.Present, T(20)),
            Stop(oldUnknown2, SpanKind.Focused, T(20)), Stop(oldBusiness, SpanKind.Present, T(20)),
        ]);
        await Apply(T(5000), started: [Start(recentUnknown, SpanKind.Focused, T(5000))]);
        await Apply(T(5010), stopped: [Stop(recentUnknown, SpanKind.Focused, T(5010))]);

        var topic = await NewTopic("acme");
        var old1 = await SignalByKey("old-1.example", "chrome", SignalSource.BrowserTab);
        await Suggestions.AddIfNewAsync(new Suggestion { Kind = SuggestionKind.AssignSignal, SignalId = old1.Id, TopicId = topic.Id, DedupKey = "assign:x" });

        var count = await Tracking.ExpireUnknownAsync(T(1000));
        Assert.Equal(2, count);

        var signals = await Tracking.GetAllSignalsAsync();
        Assert.Equal(3, signals.Count);
        var placeholder = Assert.Single(signals, s => s.Identity == ExpiredPh);
        Assert.Equal(PrivacyClass.Ignored, placeholder.Privacy);
        Assert.Equal("(wygasłe)", placeholder.DisplayName);
        Assert.Contains(signals, s => s.Identity == oldBusiness.Identity);
        Assert.Contains(signals, s => s.Identity == recentUnknown.Identity);

        // Focused [0,20) and [5,20) merged into [0,20); present [0,20) kept: durations not double-counted.
        var usage = (await Tracking.GetUsageAsync(T(-1), T(10_000))).Single(u => u.SignalId == placeholder.Id);
        Assert.Equal(TimeSpan.FromSeconds(20), usage.Focused);
        Assert.Equal(TimeSpan.FromSeconds(20), usage.Present);
        Assert.Empty(await Suggestions.GetAsync(SuggestionStatus.Pending));

        // Idempotent: nothing left to expire.
        Assert.Equal(0, await Tracking.ExpireUnknownAsync(T(1000)));
    }
}

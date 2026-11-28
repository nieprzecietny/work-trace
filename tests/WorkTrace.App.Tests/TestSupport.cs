using WorkTrace.App.Demo;
using WorkTrace.App.Reports;
using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests;

internal sealed class FakeClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset UtcNow { get; set; } = now;

    public void Advance(TimeSpan by) => UtcNow += by;
}

/// <summary>A complete in-memory app over synthetic data, without hosting.</summary>
internal sealed class TestApp
{
    /// <summary>Fixed zone so day boundaries do not depend on the machine.</summary>
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("test+1", TimeSpan.FromHours(1), "test+1", "test+1");

    public TestApp(DateTimeOffset now)
    {
        Clock = new FakeClock(now);
        Db = new InMemoryDatabase();
        Tracking = new InMemoryTrackingStore(Db);
        Topics = new InMemoryTopicStore(Db, Clock);
        Rules = new InMemoryRuleStore(Db, Clock);
        Labels = new InMemoryLabelStore(Db, Clock);
        Assignments = new InMemoryAssignmentStore(Db);
        Suggestions = new InMemorySuggestionStore(Db, Clock);
        Pins = new InMemoryPinStore(Db);
        Manual = new InMemoryManualEntryStore(Db);
        Settings = new InMemorySettingsStore(Db);
        Control = new AppControlService(Topics, Manual, Pins, Settings, Clock, new AppMode(true, true), startTimer: false);
        Reports = new ReportService(Tracking, Topics, Assignments, Pins, Manual, Settings,
            new NaiveAllocationEngine(), new SimpleAllocationSummarizer(), Clock, Zone);
    }

    public FakeClock Clock { get; }
    public InMemoryDatabase Db { get; }
    public InMemoryTrackingStore Tracking { get; }
    public InMemoryTopicStore Topics { get; }
    public InMemoryRuleStore Rules { get; }
    public InMemoryLabelStore Labels { get; }
    public InMemoryAssignmentStore Assignments { get; }
    public InMemorySuggestionStore Suggestions { get; }
    public InMemoryPinStore Pins { get; }
    public InMemoryManualEntryStore Manual { get; }
    public InMemorySettingsStore Settings { get; }
    public AppControlService Control { get; }
    public ReportService Reports { get; }

    public Task<Topic> TopicAsync(string name, long? parent = null, bool billable = true) =>
        Topics.CreateAsync(new Topic { Name = name, ParentId = parent, Billable = billable });

    public long Signal(SignalSource source, string key, PrivacyClass privacy = PrivacyClass.Business)
    {
        lock (Db.Sync)
        {
            var signal = new Signal
            {
                Id = Db.NextId(),
                Identity = new SignalKey(source, "test", key),
                DisplayName = key,
                Privacy = privacy,
                FirstSeenUtc = Clock.UtcNow.AddDays(-30),
                LastSeenUtc = Clock.UtcNow,
            };
            Db.Signals.Add(signal);
            return signal.Id;
        }
    }

    public void Assign(long signal, Disposition disposition, long? topic = null)
    {
        lock (Db.Sync)
        {
            Db.Assignments.Add(new Assignment { SignalId = signal, Disposition = disposition, TopicId = topic });
        }
    }

    public void Focus(long signal, DateTimeOffset start, DateTimeOffset end)
    {
        lock (Db.Sync)
        {
            Db.Spans.Add(new Span(Db.NextId(), signal, SpanKind.Focused, start, end));
            Db.Spans.Add(new Span(Db.NextId(), signal, SpanKind.Present, start, end));
        }
    }

    public void State(SessionState state, DateTimeOffset start, DateTimeOffset end)
    {
        lock (Db.Sync)
        {
            Db.SessionStates.Add(new SessionStateSpan(Db.NextId(), state, start, end));
        }
    }
}

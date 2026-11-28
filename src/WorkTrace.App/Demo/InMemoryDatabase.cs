using WorkTrace.Core.Model;

namespace WorkTrace.App.Demo;

/// <summary>Shared state of the in-memory stores (demo mode and tests). Every access goes through <see cref="Sync"/>.</summary>
public sealed class InMemoryDatabase
{
    public Lock Sync { get; } = new();

    public List<Topic> Topics { get; } = [];
    public List<Rule> Rules { get; } = [];
    public List<Label> Labels { get; } = [];
    public List<Assignment> Assignments { get; } = [];
    public List<Suggestion> Suggestions { get; } = [];
    public List<Pin> Pins { get; } = [];
    public List<ManualEntry> ManualEntries { get; } = [];
    public List<Signal> Signals { get; } = [];

    /// <summary>Closed and open spans. Open spans are listed in <see cref="OpenSpans"/>; their EndUtc is the last heartbeat.</summary>
    public List<Span> Spans { get; } = [];
    public HashSet<long> OpenSpans { get; } = [];

    public List<SessionStateSpan> SessionStates { get; } = [];
    public long? OpenSessionStateId { get; set; }

    public TrackerSettings Settings { get; set; } = new();

    private long _nextId;

    public long NextId() => Interlocked.Increment(ref _nextId);
}

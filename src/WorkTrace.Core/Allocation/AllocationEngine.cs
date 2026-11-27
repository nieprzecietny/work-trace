using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Core.Allocation;

/// <summary>
/// Turns spans, session states, assignments, pins and manual entries into per-thread slices
/// (design section 4). Pure and deterministic; all boundaries are computed in UTC ticks.
/// </summary>
/// <remarks>
/// Every rule is turned into a set of half-open timeline items (session state, focused piece, present piece,
/// "recently touched" window, pin, manual entry). Their boundaries are the change points of the elementary
/// intervals; a sweep over the clipped range [FromUtc, ToUtc) evaluates each interval once.
/// </remarks>
public sealed class AllocationEngine : IAllocationEngine
{
    private const long OverlapMinTicks = TimeSpan.TicksPerSecond * 60;

    public AllocationResult Allocate(AllocationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var from = input.FromUtc.UtcTicks;
        var to = input.ToUtc.UtcTicks;
        if (to <= from)
        {
            return new AllocationResult([], [], []);
        }

        var items = BuildItems(input, from, to);
        var run = new Sweep(input.Settings, from, to);
        run.Execute(items);
        return run.Result();
    }

    private static List<Item> BuildItems(AllocationInput input, long from, long to)
    {
        var settings = input.Settings;
        var now = input.NowUtc.UtcTicks;
        var resolver = new AssignmentResolver(input.Assignments);
        var minTouch = Math.Max(0, (long)settings.MinTouchSeconds) * TimeSpan.TicksPerSecond;
        var globalDecay = Math.Max(0, (long)settings.DecayMinutes) * TimeSpan.TicksPerMinute;
        var decayByTopic = new Dictionary<long, long>();
        foreach (var topic in input.Topics)
        {
            if (topic.DecayMinutes is { } own)
            {
                decayByTopic[topic.Id] = Math.Max(0, (long)own) * TimeSpan.TicksPerMinute;
            }
        }

        var items = new List<Item>(input.Spans.Count * 2 + input.SessionStates.Count + 16);
        var focused = new List<Item>();

        void Add(Item item)
        {
            // Clip to the output range; data before FromUtc only matters through derived windows.
            item.Start = Math.Max(item.Start, from);
            item.End = Math.Min(item.End, to);
            if (item.End > item.Start)
            {
                items.Add(item);
            }
        }

        foreach (var state in input.SessionStates)
        {
            Add(new Item
            {
                Kind = ItemKind.State,
                Start = state.StartUtc.UtcTicks,
                End = state.EndUtc.UtcTicks,
                State = state.State,
                Order = state.Id,
            });
        }

        foreach (var span in input.Spans)
        {
            var start = span.StartUtc.UtcTicks;
            var end = span.EndUtc.UtcTicks;
            if (end <= start)
            {
                continue;
            }

            // Unknown signals are treated as the least specific source (Window).
            var source = input.SignalSources.TryGetValue(span.SignalId, out var s) ? s : SignalSource.Window;
            if (SignalSpecificity.IsContextOnly(source))
            {
                continue;
            }

            var pieces = resolver.Split(span.SignalId, start, end);
            if (span.Kind == SpanKind.Present)
            {
                foreach (var piece in pieces)
                {
                    if (piece.Thread.IsTopic)
                    {
                        Add(new Item { Kind = ItemKind.Present, Start = piece.Start, End = piece.End, Thread = piece.Thread });
                    }
                }

                continue;
            }

            if (span.Kind != SpanKind.Focused)
            {
                continue;
            }

            var specificity = SignalSpecificity.Of(source);
            foreach (var piece in pieces)
            {
                focused.Add(new Item
                {
                    Kind = ItemKind.Winner,
                    Start = piece.Start,
                    End = piece.End,
                    Thread = piece.Thread,
                    Specificity = specificity,
                    Order = start,
                    SignalId = span.SignalId,
                });
            }
        }

        // The focus winner is evaluated over all loaded data (lookback included) and regardless of session
        // state. In Active it is the computer foreground; its topic periods are the touches.
        foreach (var (start, end, thread) in FocusWinners(focused))
        {
            Add(new Item { Kind = ItemKind.Winner, Start = start, End = end, Thread = thread });

            // A touch: a maximal winner period of at least MinTouchSeconds. The topic is touched from
            // periodStart + MinTouchSeconds until periodEnd + decay.
            if (thread.IsTopic && end - start >= minTouch)
            {
                var decay = decayByTopic.TryGetValue(thread.TopicId!.Value, out var own) ? own : globalDecay;
                Add(new Item
                {
                    Kind = ItemKind.Recent,
                    Start = start + minTouch,
                    End = SaturatingAdd(end, decay),
                    Thread = thread,
                });
            }
        }

        var pinCap = Math.Max(0, (long)settings.PinMaxMinutes) * TimeSpan.TicksPerMinute;
        foreach (var pin in input.Pins)
        {
            var start = pin.StartUtc.UtcTicks;
            var end = pin.EndUtc?.UtcTicks ?? (pinCap > 0 ? Math.Min(now, SaturatingAdd(start, pinCap)) : now);
            Add(new Item { Kind = ItemKind.Pin, Start = start, End = end, Thread = ThreadKey.Topic(pin.TopicId) });
        }

        var manualCap = Math.Max(0, (long)settings.ManualTimerMaxHours) * TimeSpan.TicksPerHour;
        foreach (var entry in input.ManualEntries)
        {
            var start = entry.StartUtc.UtcTicks;
            var end = entry.EndUtc?.UtcTicks ?? (manualCap > 0 ? Math.Min(now, SaturatingAdd(start, manualCap)) : now);
            Add(new Item
            {
                Kind = ItemKind.Manual,
                Start = start,
                End = end,
                TopicId = entry.TopicId,
                Order = entry.Id,
            });
        }

        return items;
    }

    /// <summary>
    /// Maximal periods of a constant focus winner. Among the focused pieces covering an instant, the most
    /// specific one whose resolution is not Unassigned decides; if every one is Unassigned the winner is
    /// Unassigned; without any focused piece there is no winner.
    /// </summary>
    private static List<(long Start, long End, ThreadKey Thread)> FocusWinners(List<Item> pieces)
    {
        var periods = new List<(long Start, long End, ThreadKey Thread)>();
        if (pieces.Count == 0)
        {
            return periods;
        }

        var points = new List<long>(pieces.Count * 2);
        foreach (var piece in pieces)
        {
            points.Add(piece.Start);
            points.Add(piece.End);
        }

        points.Sort();
        pieces.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        var active = new List<Item>();
        var next = 0;
        for (var i = 0; i < points.Count - 1; i++)
        {
            var t = points[i];
            var end = points[i + 1];
            if (end == t)
            {
                continue;
            }

            active.RemoveAll(p => p.End <= t);
            while (next < pieces.Count && pieces[next].Start <= t)
            {
                active.Add(pieces[next++]);
            }

            if (active.Count == 0)
            {
                continue;
            }

            Item? best = null;
            foreach (var piece in active)
            {
                if (piece.Thread.Bucket != AllocationBucket.Unassigned && IsBetterForeground(piece, best))
                {
                    best = piece;
                }
            }

            var thread = best?.Thread ?? ThreadKey.Unassigned;
            if (periods.Count > 0 && periods[^1].End == t && periods[^1].Thread == thread)
            {
                periods[^1] = (periods[^1].Start, end, thread);
            }
            else
            {
                periods.Add((t, end, thread));
            }
        }

        return periods;
    }

    /// <summary>Higher specificity wins, then the more recently started focus, then the lower signal id.</summary>
    private static bool IsBetterForeground(Item candidate, Item? best)
    {
        if (best is null)
        {
            return true;
        }

        if (candidate.Specificity != best.Specificity)
        {
            return candidate.Specificity > best.Specificity;
        }

        if (candidate.Order != best.Order)
        {
            return candidate.Order > best.Order;
        }

        return candidate.SignalId < best.SignalId;
    }

    private static long SaturatingAdd(long a, long b) => a > long.MaxValue - b ? long.MaxValue : a + b;

    private enum ItemKind
    {
        State,
        /// <summary>Main sweep: a focus-winner period. Winner pass: one focused piece.</summary>
        Winner,
        Present,
        Recent,
        Pin,
        Manual,
    }

    private sealed class Item
    {
        public ItemKind Kind;
        public long Start;
        public long End;
        public ThreadKey Thread;
        public SessionState State;
        public int Specificity;
        /// <summary>State: row id. Focused piece: span start (tie-break). Manual: entry id.</summary>
        public long Order;
        public long SignalId;
        public long? TopicId;
    }

    private sealed class SliceBuilder
    {
        public long Start;
        public long End;
        public ThreadKey Thread;
        public bool IsForeground;
        public bool IsManual;
        public ThreadShares Shares;
    }

    private sealed class Sweep(TrackerSettings settings, long from, long to)
    {
        private readonly List<Item> _active = [];
        private readonly Dictionary<long, int> _present = [];
        private readonly Dictionary<long, int> _recent = [];
        private readonly Dictionary<long, int> _pins = [];

        private readonly List<SliceBuilder> _slices = [];
        private readonly Dictionary<ThreadKey, SliceBuilder> _lastSlice = [];

        private readonly List<GapSlice> _gaps = [];
        private long _gapStart = -1;
        private long _gapEnd = -1;
        private readonly Dictionary<SessionState, long> _gapStateTicks = [];

        private readonly List<OverlapWarning> _overlaps = [];
        private readonly Dictionary<long, (long Start, long End)> _overlapRuns = [];

        // Per-interval scratch.
        private readonly List<long> _manualTopics = [];
        private readonly List<ThreadKey> _background = [];
        private readonly List<ThreadKey> _foreground = [];

        public void Execute(List<Item> items)
        {
            var points = new List<long>(items.Count * 2 + 2) { from, to };
            foreach (var item in items)
            {
                points.Add(item.Start);
                points.Add(item.End);
            }

            points.Sort();
            var distinct = 0;
            for (var i = 0; i < points.Count; i++)
            {
                if (distinct == 0 || points[i] != points[distinct - 1])
                {
                    points[distinct++] = points[i];
                }
            }

            items.Sort(static (a, b) => a.Start.CompareTo(b.Start));

            var next = 0;
            for (var i = 0; i < distinct - 1; i++)
            {
                var t = points[i];
                var end = points[i + 1];

                RemoveExpired(t);
                while (next < items.Count && items[next].Start <= t)
                {
                    AddActive(items[next++]);
                }

                Evaluate(t, end);
            }

            FlushGap();
            foreach (var entryId in _overlapRuns.Keys.ToList())
            {
                FlushOverlap(entryId);
            }
        }

        public AllocationResult Result()
        {
            var slices = _slices
                .OrderBy(s => s.Start)
                .ThenBy(s => s.Thread)
                .Select(s => new AllocationSlice
                {
                    StartUtc = new DateTimeOffset(s.Start, TimeSpan.Zero),
                    EndUtc = new DateTimeOffset(s.End, TimeSpan.Zero),
                    Bucket = s.Thread.Bucket,
                    TopicId = s.Thread.TopicId,
                    IsForeground = s.IsForeground,
                    IsManual = s.IsManual,
                    WeightedShare = s.Shares.Weighted,
                    EqualShare = s.Shares.Equal,
                    FullShare = s.Shares.Full,
                    ForegroundOnlyShare = s.Shares.ForegroundOnly,
                })
                .ToList();

            var overlaps = _overlaps
                .OrderBy(o => o.ManualEntryId)
                .ThenBy(o => o.StartUtc)
                .ToList();

            return new AllocationResult(slices, _gaps, overlaps);
        }

        private void AddActive(Item item)
        {
            _active.Add(item);
            Counter(item.Kind)?.Increment(item.Thread.TopicId!.Value);
        }

        private void RemoveExpired(long t)
        {
            for (var i = _active.Count - 1; i >= 0; i--)
            {
                var item = _active[i];
                if (item.End > t)
                {
                    continue;
                }

                Counter(item.Kind)?.Decrement(item.Thread.TopicId!.Value);
                _active[i] = _active[^1];
                _active.RemoveAt(_active.Count - 1);
            }
        }

        private Dictionary<long, int>? Counter(ItemKind kind) => kind switch
        {
            ItemKind.Present => _present,
            ItemKind.Recent => _recent,
            ItemKind.Pin => _pins,
            _ => null,
        };

        private void Evaluate(long start, long end)
        {
            SessionState? state = null;
            Item? stateItem = null;
            ThreadKey? winner = null;
            var anyManual = false;
            _manualTopics.Clear();

            foreach (var item in _active)
            {
                switch (item.Kind)
                {
                    case ItemKind.State:
                        // Overlapping rows should not exist; the latest-starting (then highest id) one wins.
                        if (stateItem is null || item.Start > stateItem.Start
                            || (item.Start == stateItem.Start && item.Order > stateItem.Order))
                        {
                            stateItem = item;
                        }

                        break;
                    case ItemKind.Manual:
                        anyManual = true;
                        if (item.TopicId is { } topicId && !_manualTopics.Contains(topicId))
                        {
                            _manualTopics.Add(topicId);
                        }

                        break;
                    case ItemKind.Winner:
                        winner = item.Thread;
                        break;
                }
            }

            state = stateItem?.State;
            var isActive = state == SessionState.Active;
            var isIdle = state == SessionState.Idle;

            var computer = isActive ? winner : null;

            _manualTopics.Sort();
            _foreground.Clear();
            _background.Clear();
            var manualForeground = _manualTopics.Count > 0;

            if (manualForeground)
            {
                foreach (var topicId in _manualTopics)
                {
                    _foreground.Add(ThreadKey.Topic(topicId));
                }

                if (computer is { } c && !IsManualTopic(c))
                {
                    _background.Add(c);
                }
            }
            else if (computer is { } c)
            {
                _foreground.Add(c);
            }

            if (isActive)
            {
                foreach (var (topicId, _) in _present)
                {
                    var thread = ThreadKey.Topic(topicId);
                    if (_recent.ContainsKey(topicId) && computer != thread)
                    {
                        AddBackground(thread);
                    }
                }
            }

            if (isActive || isIdle)
            {
                foreach (var (topicId, _) in _pins)
                {
                    AddBackground(ThreadKey.Topic(topicId));
                }
            }

            _background.Sort();

            var f = _foreground.Count;
            var b = _background.Count;
            if (f + b > 0)
            {
                var release = settings.PrivateForegroundReleasesShare && f > 0
                    && _foreground.TrueForAll(static t => t.IsPrivateOrIgnored);
                var (fg, bg) = AllocationShares.Compute(f, b, settings.ForegroundWeight, release);
                foreach (var thread in _foreground)
                {
                    Emit(start, end, thread, true, manualForeground, fg);
                }

                foreach (var thread in _background)
                {
                    Emit(start, end, thread, false, false, bg);
                }
            }

            TrackGap(start, end, state, f + b == 0 && !anyManual);
            TrackOverlaps(start, end, isActive && computer is { } fgThread && !IsManualTopic(fgThread));
        }

        private bool IsManualTopic(ThreadKey thread) =>
            thread.IsTopic && _manualTopics.BinarySearch(thread.TopicId!.Value) >= 0;

        private void AddBackground(ThreadKey thread)
        {
            if (_background.Contains(thread) || _foreground.Contains(thread))
            {
                return;
            }

            _background.Add(thread);
        }

        private void Emit(long start, long end, ThreadKey thread, bool isForeground, bool isManual, ThreadShares shares)
        {
            if (_lastSlice.TryGetValue(thread, out var last)
                && last.End == start
                && last.IsForeground == isForeground
                && last.IsManual == isManual
                && last.Shares == shares)
            {
                last.End = end;
                return;
            }

            var slice = new SliceBuilder
            {
                Start = start,
                End = end,
                Thread = thread,
                IsForeground = isForeground,
                IsManual = isManual,
                Shares = shares,
            };
            _slices.Add(slice);
            _lastSlice[thread] = slice;
        }

        private void TrackGap(long start, long end, SessionState? state, bool nothingApplies)
        {
            var candidate = nothingApplies
                && state is SessionState.Idle or SessionState.Locked or SessionState.Suspended;
            if (!candidate)
            {
                FlushGap();
                return;
            }

            if (_gapStart < 0 || _gapEnd != start)
            {
                FlushGap();
                _gapStart = start;
            }

            _gapEnd = end;
            var s = state!.Value;
            _gapStateTicks[s] = _gapStateTicks.GetValueOrDefault(s) + (end - start);
        }

        private void FlushGap()
        {
            if (_gapStart >= 0)
            {
                var minTicks = Math.Max(0, (long)settings.MinGapMinutes) * TimeSpan.TicksPerMinute;
                if (_gapEnd - _gapStart >= minTicks)
                {
                    // The state covering most of the gap; ties go to Idle, then Locked.
                    var reason = SessionState.Idle;
                    var most = -1L;
                    foreach (var s in (ReadOnlySpan<SessionState>)[SessionState.Idle, SessionState.Locked, SessionState.Suspended])
                    {
                        var ticks = _gapStateTicks.GetValueOrDefault(s);
                        if (ticks > most)
                        {
                            most = ticks;
                            reason = s;
                        }
                    }

                    _gaps.Add(new GapSlice(
                        new DateTimeOffset(_gapStart, TimeSpan.Zero),
                        new DateTimeOffset(_gapEnd, TimeSpan.Zero),
                        reason switch
                        {
                            SessionState.Locked => GapReason.Locked,
                            SessionState.Suspended => GapReason.Suspended,
                            _ => GapReason.Idle,
                        }));
                }
            }

            _gapStart = -1;
            _gapEnd = -1;
            _gapStateTicks.Clear();
        }

        private void TrackOverlaps(long start, long end, bool conflicting)
        {
            foreach (var item in _active)
            {
                if (item.Kind != ItemKind.Manual)
                {
                    continue;
                }

                var entryId = item.Order;
                if (!conflicting)
                {
                    FlushOverlap(entryId);
                    continue;
                }

                if (_overlapRuns.TryGetValue(entryId, out var run) && run.End == start)
                {
                    _overlapRuns[entryId] = (run.Start, end);
                }
                else
                {
                    FlushOverlap(entryId);
                    _overlapRuns[entryId] = (start, end);
                }
            }

            // Runs of entries that are no longer active end here.
            if (_overlapRuns.Count > 0)
            {
                foreach (var entryId in _overlapRuns.Where(r => r.Value.End != end).Select(r => r.Key).ToList())
                {
                    FlushOverlap(entryId);
                }
            }
        }

        private void FlushOverlap(long entryId)
        {
            if (!_overlapRuns.Remove(entryId, out var run))
            {
                return;
            }

            if (run.End - run.Start >= OverlapMinTicks)
            {
                _overlaps.Add(new OverlapWarning(
                    entryId,
                    new DateTimeOffset(run.Start, TimeSpan.Zero),
                    new DateTimeOffset(run.End, TimeSpan.Zero)));
            }
        }
    }
}

internal static class CounterExtensions
{
    public static void Increment(this Dictionary<long, int> counter, long key) =>
        counter[key] = counter.GetValueOrDefault(key) + 1;

    public static void Decrement(this Dictionary<long, int> counter, long key)
    {
        var value = counter.GetValueOrDefault(key) - 1;
        if (value <= 0)
        {
            counter.Remove(key);
        }
        else
        {
            counter[key] = value;
        }
    }
}

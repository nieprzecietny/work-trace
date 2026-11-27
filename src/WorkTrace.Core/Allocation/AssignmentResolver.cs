using WorkTrace.Core.Model;

namespace WorkTrace.Core.Allocation;

/// <summary>
/// Resolution of a signal at a time: the scoped assignment covering t, else the unscoped one, else Unassigned.
/// When several scoped assignments cover t, the one with the latest start wins, then the earliest end, then
/// the first in input order. When several unscoped assignments exist, the first in input order wins.
/// </summary>
internal sealed class AssignmentResolver
{
    private readonly Dictionary<long, ThreadKey> _unscoped = [];
    private readonly Dictionary<long, List<Scoped>> _scoped = [];

    public AssignmentResolver(IEnumerable<Assignment> assignments)
    {
        var order = 0;
        foreach (var assignment in assignments)
        {
            if (assignment.IsScoped)
            {
                var from = assignment.FromUtc?.UtcTicks ?? long.MinValue;
                var to = assignment.ToUtc?.UtcTicks ?? long.MaxValue;
                if (to <= from)
                {
                    continue;
                }

                if (!_scoped.TryGetValue(assignment.SignalId, out var list))
                {
                    list = [];
                    _scoped[assignment.SignalId] = list;
                }

                list.Add(new Scoped(from, to, ThreadKey.Of(assignment), order++));
            }
            else
            {
                _unscoped.TryAdd(assignment.SignalId, ThreadKey.Of(assignment));
            }
        }

        foreach (var list in _scoped.Values)
        {
            // Preferred first: latest start, earliest end, input order.
            list.Sort(static (a, b) =>
            {
                var c = b.From.CompareTo(a.From);
                if (c != 0)
                {
                    return c;
                }

                c = a.To.CompareTo(b.To);
                return c != 0 ? c : a.Order.CompareTo(b.Order);
            });
        }
    }

    public ThreadKey ResolveAt(long signalId, long ticks)
    {
        if (_scoped.TryGetValue(signalId, out var list))
        {
            foreach (var scoped in list)
            {
                if (scoped.From <= ticks && ticks < scoped.To)
                {
                    return scoped.Thread;
                }
            }
        }

        return _unscoped.TryGetValue(signalId, out var thread) ? thread : ThreadKey.Unassigned;
    }

    /// <summary>Splits [start, end) into maximal pieces of constant resolution.</summary>
    public List<(long Start, long End, ThreadKey Thread)> Split(long signalId, long start, long end)
    {
        var pieces = new List<(long Start, long End, ThreadKey Thread)>(1);
        if (end <= start)
        {
            return pieces;
        }

        if (!_scoped.TryGetValue(signalId, out var list))
        {
            pieces.Add((start, end, ResolveAt(signalId, start)));
            return pieces;
        }

        var cuts = new List<long>(list.Count * 2 + 2) { start, end };
        foreach (var scoped in list)
        {
            if (scoped.From > start && scoped.From < end)
            {
                cuts.Add(scoped.From);
            }

            if (scoped.To > start && scoped.To < end)
            {
                cuts.Add(scoped.To);
            }
        }

        cuts.Sort();
        for (var i = 0; i < cuts.Count - 1; i++)
        {
            var a = cuts[i];
            var b = cuts[i + 1];
            if (b <= a)
            {
                continue;
            }

            var thread = ResolveAt(signalId, a);
            if (pieces.Count > 0 && pieces[^1].Thread == thread && pieces[^1].End == a)
            {
                pieces[^1] = (pieces[^1].Start, b, thread);
            }
            else
            {
                pieces.Add((a, b, thread));
            }
        }

        return pieces;
    }

    private readonly record struct Scoped(long From, long To, ThreadKey Thread, int Order);
}

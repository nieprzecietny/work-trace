using System.Diagnostics;

namespace WorkTrace.Capture.Windows.SystemNative;

/// <summary>
/// Time budget of one collect call: the collector's timeout minus a safety margin, or the caller's cancellation,
/// whichever comes first. Collectors check it between steps and return what they have when it is spent.
/// </summary>
internal sealed class CollectBudget
{
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private readonly TimeSpan _limit;
    private readonly CancellationToken _cancellation;

    private CollectBudget(TimeSpan limit, CancellationToken cancellation)
    {
        _limit = limit;
        _cancellation = cancellation;
    }

    internal static CollectBudget For(TimeSpan timeout, CancellationToken cancellation)
    {
        var margin = TimeSpan.FromTicks(Math.Min(TimeSpan.FromMilliseconds(300).Ticks, timeout.Ticks / 5));
        return new CollectBudget(timeout - margin, cancellation);
    }

    internal bool Expired => _cancellation.IsCancellationRequested || _watch.Elapsed >= _limit;

    internal TimeSpan Remaining
    {
        get
        {
            if (_cancellation.IsCancellationRequested)
            {
                return TimeSpan.Zero;
            }

            var left = _limit - _watch.Elapsed;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    /// <summary>Remaining time, capped at <paramref name="cap"/>.</summary>
    internal TimeSpan RemainingUpTo(TimeSpan cap) => Remaining < cap ? Remaining : cap;
}

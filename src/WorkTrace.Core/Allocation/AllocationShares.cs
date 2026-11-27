namespace WorkTrace.Core.Allocation;

/// <summary>Shares of one foreground and one background thread in every mode (design section 4, shares table).</summary>
internal readonly record struct ThreadShares(double Weighted, double Equal, double Full, double ForegroundOnly);

internal static class AllocationShares
{
    /// <summary>
    /// Computes the per-thread shares for an interval with <paramref name="f"/> foreground and <paramref name="b"/>
    /// background threads.
    /// </summary>
    /// <param name="foregroundWeight">Settings.ForegroundWeight, clamped to [0, 1].</param>
    /// <param name="releasePrivateForeground">
    /// PrivateForegroundReleasesShare is set and every foreground thread is Private or Ignored. Applies to the
    /// Weighted and Equal modes only (the modes whose shares split wall-clock time).
    /// </param>
    public static (ThreadShares Foreground, ThreadShares Background) Compute(
        int f, int b, double foregroundWeight, bool releasePrivateForeground)
    {
        var w = double.IsNaN(foregroundWeight) ? 0.7 : Math.Clamp(foregroundWeight, 0.0, 1.0);

        double weightedF = 0, weightedB = 0, equalF = 0, equalB = 0;
        if (f > 0 && b > 0)
        {
            weightedF = w / f;
            weightedB = (1 - w) / b;
        }
        else if (f > 0)
        {
            weightedF = 1.0 / f;
        }
        else if (b > 0)
        {
            weightedB = 1.0 / b;
        }

        if (f + b > 0)
        {
            equalF = equalB = 1.0 / (f + b);
        }

        if (releasePrivateForeground && f > 0 && b > 0)
        {
            weightedF = 0;
            equalF = 0;
            weightedB = 1.0 / b;
            equalB = 1.0 / b;
        }

        var foregroundOnlyF = f > 0 ? 1.0 / f : 0;

        return (
            new ThreadShares(weightedF, equalF, 1, foregroundOnlyF),
            new ThreadShares(weightedB, equalB, 1, 0));
    }
}

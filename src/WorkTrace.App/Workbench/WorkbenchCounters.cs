using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Workbench;

/// <param name="Unknown">Signals with Privacy Unknown waiting for triage (placeholders excluded).</param>
/// <param name="Suggestions">Pending suggestions shown on Sugestie.</param>
/// <param name="Gaps">Open gaps of the last seven local days, today included.</param>
public sealed record NavCounts(int Unknown, int Suggestions, int Gaps)
{
    public static NavCounts Empty { get; } = new(0, 0, 0);
}

/// <summary>The numbers next to the navigation entries.</summary>
public interface IWorkbenchCounters
{
    Task<NavCounts> GetAsync(CancellationToken ct = default);
}

public sealed class WorkbenchCounters(ITrackingStore tracking, ISuggestionService suggestions, IGapService gaps) : IWorkbenchCounters
{
    public const int GapDays = 7;

    public async Task<NavCounts> GetAsync(CancellationToken ct = default)
    {
        var unknown = (await tracking.GetAllSignalsAsync(ct)).Count(s => s.Privacy == PrivacyClass.Unknown && !s.Identity.IsPlaceholder);
        return new NavCounts(unknown, await suggestions.CountAsync(ct), await gaps.CountRecentAsync(GapDays, ct));
    }
}

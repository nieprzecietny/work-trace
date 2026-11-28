using WorkTrace.Core.Model;

namespace WorkTrace.App.Reports;

/// <param name="From">First local day (inclusive).</param>
/// <param name="To">Last local day (inclusive).</param>
public sealed record ReportRequest(DateOnly From, DateOnly To, AllocationMode Mode, RoundingRule Rounding);

/// <summary>One line of the report table.</summary>
/// <param name="TopicId">Set for topic rows; null for the Unassigned / Private / Ignored rows.</param>
/// <param name="Path">Full topic path ("acme / Modernizacja sieci"); the bucket name for other rows.</param>
/// <param name="Depth">0 for clients and other roots.</param>
/// <param name="Days">Per-day durations, aligned with <see cref="Report.Days"/>. Topic rows include their subtree.</param>
/// <param name="Total">Sum of <paramref name="Days"/>.</param>
/// <param name="Own">The topic's own time without its children.</param>
/// <param name="Manual">Manual-entry part of <paramref name="Total"/>.</param>
public sealed record ReportRow(
    AllocationBucket Bucket,
    long? TopicId,
    string Name,
    string Path,
    string? Code,
    int Depth,
    bool HasChildren,
    bool Billable,
    string? Color,
    IReadOnlyList<TimeSpan> Days,
    TimeSpan Total,
    TimeSpan Own,
    TimeSpan Manual);

/// <param name="TopicRows">Topic tree rows with time, depth-first; parents carry subtree totals.</param>
/// <param name="OtherRows">Unassigned, Private and Ignored, always present, shown separately.</param>
/// <param name="DayTotals">Per-day sum of all topics (root rows), aligned with <see cref="Days"/>.</param>
/// <param name="TopicTotal">Sum over all topics.</param>
/// <param name="BillableTotal">Sum over billable topics (own time of each billable topic).</param>
/// <param name="Totals">Raw summarizer output, for callers that need it.</param>
public sealed record Report(
    ReportRequest Request,
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    IReadOnlyList<DateOnly> Days,
    IReadOnlyList<ReportRow> TopicRows,
    IReadOnlyList<ReportRow> OtherRows,
    IReadOnlyList<TimeSpan> DayTotals,
    TimeSpan TopicTotal,
    TimeSpan BillableTotal,
    IReadOnlyList<TopicTotal> Totals);

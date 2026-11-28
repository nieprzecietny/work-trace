using WorkTrace.Core.Model;

namespace WorkTrace.App.Reports;

/// <summary>
/// Loads everything the allocation engine needs for a period (with the decay lookback), runs the engine and
/// the summarizer. Used by Raporty and the exports; the Dziś / Luki pages of the integration phase reuse it.
/// </summary>
public interface IReportService
{
    /// <summary>Local time zone used for days.</summary>
    TimeZoneInfo Zone { get; }

    /// <summary>UTC bounds of the local days [from, to] (to inclusive).</summary>
    (DateTimeOffset FromUtc, DateTimeOffset ToUtc) RangeOf(DateOnly from, DateOnly to);

    /// <summary>Stores → <see cref="AllocationInput"/>; data is loaded from <c>fromUtc - Lookback</c>.</summary>
    Task<AllocationInput> LoadInputAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);

    /// <summary><see cref="LoadInputAsync"/> followed by the engine.</summary>
    Task<AllocationResult> AllocateAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);

    /// <summary>Allocation, summary and the topic-tree table for the Raporty page and the exports.</summary>
    Task<Report> BuildAsync(ReportRequest request, CancellationToken ct = default);
}

using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Reports;

/// <summary>
/// File downloads for the Raporty page: <c>/export/report.csv</c> and <c>/export/report.xlsx</c> with query
/// <c>from</c>, <c>to</c> (yyyy-MM-dd), <c>mode</c> (AllocationMode name), <c>round</c> (minutes), <c>up</c> (true/false).
/// Behind the dashboard cookie like everything else.
/// </summary>
public static class ReportEndpoints
{
    public static string Url(string format, ReportRequest request) =>
        $"/export/report.{format}?from={request.From:yyyy-MM-dd}&to={request.To:yyyy-MM-dd}" +
        $"&mode={request.Mode}&round={request.Rounding.Minutes.ToString(CultureInfo.InvariantCulture)}" +
        $"&up={(request.Rounding.RoundUp ? "true" : "false")}";

    public static void MapReportExports(this IEndpointRouteBuilder app)
    {
        app.MapGet("/export/report.csv", async (HttpContext http, [FromServices] IReportService reports, [FromServices] ISettingsStore settings, CancellationToken ct) =>
        {
            if (await ParseAsync(http.Request.Query, settings, ct) is not { } request)
            {
                return Results.BadRequest("Nieprawidłowe parametry raportu.");
            }

            var report = await reports.BuildAsync(request, ct);
            return Results.File(ReportExport.ToCsv(report), "text/csv; charset=utf-8", ReportExport.FileName(report, "csv"));
        });

        app.MapGet("/export/report.xlsx", async (HttpContext http, [FromServices] IReportService reports, [FromServices] ISettingsStore settings, CancellationToken ct) =>
        {
            if (await ParseAsync(http.Request.Query, settings, ct) is not { } request)
            {
                return Results.BadRequest("Nieprawidłowe parametry raportu.");
            }

            var report = await reports.BuildAsync(request, ct);
            return Results.File(
                ReportExport.ToXlsx(report),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                ReportExport.FileName(report, "xlsx"));
        });
    }

    internal static async Task<ReportRequest?> ParseAsync(IQueryCollection query, ISettingsStore settings, CancellationToken ct)
    {
        if (!DateOnly.TryParseExact(query["from"].ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)
            || !DateOnly.TryParseExact(query["to"].ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to)
            || to < from
            || to.DayNumber - from.DayNumber > 366)
        {
            return null;
        }

        var current = await settings.GetAsync(ct);
        var mode = current.DefaultMode;
        if (query.TryGetValue("mode", out var modeText)
            && (!Enum.TryParse(modeText.ToString(), ignoreCase: true, out mode) || !Enum.IsDefined(mode)))
        {
            return null;
        }

        var round = current.RoundingMinutes;
        if (query.TryGetValue("round", out var roundText)
            && (!int.TryParse(roundText.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out round) || round > 24 * 60))
        {
            return null;
        }

        var up = string.Equals(query["up"].ToString(), "true", StringComparison.OrdinalIgnoreCase);
        return new ReportRequest(from, to, mode, new RoundingRule(round, up));
    }
}

using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using WorkTrace.App.Services;

namespace WorkTrace.App.Reports;

/// <summary>
/// CSV and XLSX exports of a <see cref="Report"/>. Topic-level totals only: topic paths, codes and hours.
/// Never signal content (titles, hosts, paths, URLs).
/// Layout (both formats): header row, then one row per topic (depth-first, parents carry subtree totals),
/// then the Unassigned / Private / Ignored rows. Hours are decimal.
/// </summary>
public static class ReportExport
{
    public const string ColumnPath = "Temat";
    public const string ColumnLevel = "Poziom";
    public const string ColumnCode = "Kod";
    public const string ColumnBillable = "Rozliczalny";
    public const string ColumnTotal = "Suma [h]";
    public const string ColumnManual = "W tym ręcznie [h]";
    public const string ColumnKind = "Rodzaj";

    public static string FileName(Report report, string extension) =>
        $"worktrace-{report.Request.From:yyyy-MM-dd}_{report.Request.To:yyyy-MM-dd}.{extension}";

    public static IReadOnlyList<string> Header(Report report) =>
    [
        ColumnKind, ColumnPath, ColumnLevel, ColumnCode, ColumnBillable,
        .. report.Days.Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        ColumnTotal, ColumnManual,
    ];

    private static IEnumerable<ReportRow> Rows(Report report) => report.TopicRows.Concat(report.OtherRows);

    /// <summary>UTF-8 with BOM, semicolon-separated, decimal comma (opens directly in Polish Excel).</summary>
    public static byte[] ToCsv(Report report)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(';', Header(report).Select(Escape)));
        foreach (var row in Rows(report))
        {
            var cells = new List<string>
            {
                Kind(row),
                row.Path,
                (row.Depth + 1).ToString(CultureInfo.InvariantCulture),
                row.Code ?? "",
                row.TopicId is null ? "" : row.Billable ? "tak" : "nie",
            };
            cells.AddRange(row.Days.Select(Fmt.Hours));
            cells.Add(Fmt.Hours(row.Total));
            cells.Add(Fmt.Hours(row.Manual));
            sb.AppendLine(string.Join(';', cells.Select(Escape)));
        }

        var preamble = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        return [.. preamble, .. body];
    }

    public static byte[] ToXlsx(Report report)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Raport");
        var header = Header(report);
        for (var c = 0; c < header.Count; c++)
        {
            sheet.Cell(1, c + 1).Value = header[c];
        }

        sheet.Row(1).Style.Font.Bold = true;
        var r = 2;
        foreach (var row in Rows(report))
        {
            var c = 1;
            sheet.Cell(r, c++).Value = Kind(row);
            sheet.Cell(r, c).Value = row.Path;
            sheet.Cell(r, c++).Style.Alignment.Indent = row.Depth;
            sheet.Cell(r, c++).Value = row.Depth + 1;
            sheet.Cell(r, c++).Value = row.Code ?? "";
            sheet.Cell(r, c++).Value = row.TopicId is null ? "" : row.Billable ? "tak" : "nie";
            foreach (var day in row.Days)
            {
                SetHours(sheet.Cell(r, c++), day);
            }

            SetHours(sheet.Cell(r, c++), row.Total);
            SetHours(sheet.Cell(r, c), row.Manual);
            if (row.Depth == 0)
            {
                sheet.Row(r).Style.Font.Bold = row.TopicId is not null;
            }

            r++;
        }

        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents();

        var meta = workbook.Worksheets.Add("Parametry");
        meta.Cell(1, 1).Value = "Od";
        meta.Cell(1, 2).Value = report.Request.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        meta.Cell(2, 1).Value = "Do";
        meta.Cell(2, 2).Value = report.Request.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        meta.Cell(3, 1).Value = "Tryb podziału";
        meta.Cell(3, 2).Value = Fmt.Mode(report.Request.Mode);
        meta.Cell(4, 1).Value = "Zaokrąglenie [min]";
        meta.Cell(4, 2).Value = report.Request.Rounding.Minutes;
        meta.Cell(5, 1).Value = "Zaokrąglenie w górę";
        meta.Cell(5, 2).Value = report.Request.Rounding.RoundUp ? "tak" : "nie";
        meta.Columns().AdjustToContents();

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void SetHours(IXLCell cell, TimeSpan value)
    {
        cell.Value = Math.Round(value.TotalHours, 2);
        cell.Style.NumberFormat.Format = "0.00";
    }

    private static string Kind(ReportRow row) => row.TopicId is null ? Fmt.Bucket(row.Bucket) : "Temat";

    private static string Escape(string value) =>
        value.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
}

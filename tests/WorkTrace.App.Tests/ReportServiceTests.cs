using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using WorkTrace.App.Reports;
using WorkTrace.App.Services;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests;

public sealed class ReportServiceTests
{
    private static readonly DateOnly Monday = new(2026, 11, 23);
    private const string SecretSignal = "srv-hidden.acme.example";

    private readonly TestApp _app = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
    private long _task;
    private long _globex;
    private long _internal;

    /// <summary>Local wall-clock time in the test zone (UTC+1).</summary>
    private static DateTimeOffset L(DateOnly day, int hour, int minute = 0) =>
        new DateTimeOffset(day.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(1)).ToUniversalTime();

    private async Task SeedAsync()
    {
        var acme = await _app.TopicAsync("acme");
        var project = await _app.TopicAsync("Projekt", acme.Id);
        _task = (await _app.TopicAsync("Zadanie", project.Id)).Id;
        _globex = (await _app.TopicAsync("globex")).Id;
        _internal = (await _app.TopicAsync("Wewnętrzne", billable: false)).Id;
        await _app.Topics.UpdateAsync((await _app.Topics.FindAsync(acme.Id))! with { Code = "ACME" });

        var rdp = _app.Signal(SignalSource.Rdp, SecretSignal);
        var unassigned = _app.Signal(SignalSource.Window, "notatki", PrivacyClass.Unknown);
        var privateSignal = _app.Signal(SignalSource.BrowserTab, SignalKey.PrivateKey, PrivacyClass.Private);
        var ignored = _app.Signal(SignalSource.Window, "odtwarzacz", PrivacyClass.Ignored);
        var mail = _app.Signal(SignalSource.Window, "poczta");
        _app.Assign(rdp, Disposition.Topic, _task);
        _app.Assign(privateSignal, Disposition.Private);
        _app.Assign(ignored, Disposition.Ignored);
        _app.Assign(mail, Disposition.Topic, _internal);

        _app.State(SessionState.Active, L(Monday, 9), L(Monday, 12));
        _app.Focus(rdp, L(Monday, 9), L(Monday, 10));
        _app.Focus(unassigned, L(Monday, 10), L(Monday, 10, 30));
        _app.Focus(privateSignal, L(Monday, 10, 30), L(Monday, 10, 45));
        _app.Focus(ignored, L(Monday, 10, 45), L(Monday, 11));
        _app.Focus(mail, L(Monday, 11), L(Monday, 11, 30));

        // Off-computer work with no session state at all still accrues.
        await _app.Manual.CreateAsync(new ManualEntry { TopicId = _globex, StartUtc = L(Monday, 13), EndUtc = L(Monday, 14, 30), Activity = "lutowanie" });

        var tuesday = Monday.AddDays(1);
        _app.State(SessionState.Active, L(tuesday, 9), L(tuesday, 10));
        _app.Focus(rdp, L(tuesday, 9), L(tuesday, 9, 20));

        // Locked time accrues nothing.
        _app.State(SessionState.Locked, L(tuesday, 10), L(tuesday, 11));
        _app.Focus(rdp, L(tuesday, 10), L(tuesday, 11));
    }

    private Task<Report> BuildAsync(RoundingRule? rounding = null, DateOnly? to = null) =>
        _app.Reports.BuildAsync(new ReportRequest(Monday, to ?? Monday.AddDays(1), AllocationMode.Weighted, rounding ?? RoundingRule.None));

    [Fact]
    public async Task Topic_rows_roll_up_the_tree_with_per_day_columns()
    {
        await SeedAsync();

        var report = await BuildAsync();

        Assert.Equal([Monday, Monday.AddDays(1)], report.Days);
        var acme = report.TopicRows.Single(r => r.Path == "acme");
        var task = report.TopicRows.Single(r => r.TopicId == _task);
        Assert.Equal(0, acme.Depth);
        Assert.True(acme.HasChildren);
        Assert.Equal("ACME", acme.Code);
        Assert.Equal(2, task.Depth);
        Assert.Equal("acme / Projekt / Zadanie", task.Path);
        Assert.Equal([TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(20)], acme.Days);
        Assert.Equal(TimeSpan.FromMinutes(80), acme.Total);
        Assert.Equal(TimeSpan.Zero, acme.Own);
        Assert.Equal(TimeSpan.FromMinutes(80), task.Own);

        // Depth-first order: acme, Projekt, Zadanie before the next root.
        var order = report.TopicRows.Select(r => r.Name).ToList();
        Assert.True(order.IndexOf("Zadanie") < order.IndexOf("globex"));
    }

    [Fact]
    public async Task Manual_entries_count_and_are_reported_as_manual()
    {
        await SeedAsync();

        var report = await BuildAsync();

        var globex = report.TopicRows.Single(r => r.TopicId == _globex);
        Assert.Equal(TimeSpan.FromMinutes(90), globex.Total);
        Assert.Equal(TimeSpan.FromMinutes(90), globex.Manual);
        Assert.Equal(TimeSpan.Zero, report.TopicRows.Single(r => r.TopicId == _task).Manual);
    }

    [Fact]
    public async Task Unassigned_private_and_ignored_are_separate_rows()
    {
        await SeedAsync();

        var report = await BuildAsync();

        Assert.Equal(
            [AllocationBucket.Unassigned, AllocationBucket.Private, AllocationBucket.Ignored],
            report.OtherRows.Select(r => r.Bucket));
        Assert.Equal(TimeSpan.FromMinutes(30), report.OtherRows[0].Total);
        Assert.Equal(TimeSpan.FromMinutes(15), report.OtherRows[1].Total);
        Assert.Equal(TimeSpan.FromMinutes(15), report.OtherRows[2].Total);
        Assert.All(report.TopicRows, r => Assert.NotNull(r.TopicId));
    }

    [Fact]
    public async Task Totals_and_billable_total()
    {
        await SeedAsync();

        var report = await BuildAsync();

        // acme 80 + globex 90 + internal 30
        Assert.Equal(TimeSpan.FromMinutes(200), report.TopicTotal);
        Assert.Equal(TimeSpan.FromMinutes(170), report.BillableTotal);
        Assert.Equal([TimeSpan.FromMinutes(180), TimeSpan.FromMinutes(20)], report.DayTotals);
        Assert.False(report.TopicRows.Single(r => r.TopicId == _internal).Billable);
    }

    [Fact]
    public async Task Rounding_applies_per_topic_per_day()
    {
        await SeedAsync();

        var nearest = await BuildAsync(new RoundingRule(15));
        var up = await BuildAsync(new RoundingRule(15, RoundUp: true));

        var taskNearest = nearest.TopicRows.Single(r => r.TopicId == _task);
        var taskUp = up.TopicRows.Single(r => r.TopicId == _task);
        Assert.Equal([TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(15)], taskNearest.Days);
        Assert.Equal([TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(30)], taskUp.Days);
    }

    [Fact]
    public async Task Load_input_reaches_back_by_the_decay_lookback()
    {
        await SeedAsync();
        var topic = await _app.Topics.FindAsync(_task);
        await _app.Topics.UpdateAsync(topic! with { DecayMinutes = 90 });
        var (fromUtc, toUtc) = _app.Reports.RangeOf(Monday.AddDays(1), Monday.AddDays(1));

        var input = await _app.Reports.LoadInputAsync(fromUtc, toUtc);

        Assert.Equal(fromUtc, input.FromUtc);
        Assert.Equal(toUtc, input.ToUtc);
        Assert.Equal(_app.Clock.UtcNow, input.NowUtc);
        // Monday's spans end 12:30 local the day before, far outside 90 min; Tuesday's are in.
        Assert.All(input.Spans, s => Assert.True(s.EndUtc > fromUtc - TimeSpan.FromMinutes(90)));
        Assert.NotEmpty(input.Spans);
        Assert.All(input.Spans, s => Assert.True(input.SignalSources.ContainsKey(s.SignalId)));
    }

    [Fact]
    public async Task Range_of_local_days_is_converted_to_utc()
    {
        var (from, to) = _app.Reports.RangeOf(Monday, Monday);

        Assert.Equal(new DateTimeOffset(2026, 11, 22, 23, 0, 0, TimeSpan.Zero), from);
        Assert.Equal(new DateTimeOffset(2026, 11, 23, 23, 0, 0, TimeSpan.Zero), to);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Csv_export_parses_back_and_contains_topic_totals_only()
    {
        await SeedAsync();
        var report = await BuildAsync();

        var bytes = ReportExport.ToCsv(report);

        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.DoesNotContain(SecretSignal, text);
        Assert.DoesNotContain("notatki", text);
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(';')).ToList();
        var header = lines[0];
        Assert.Equal(ReportExport.ColumnPath, header[1]);
        Assert.Equal("2026-11-23", header[5]);
        Assert.Equal("2026-11-24", header[6]);
        Assert.Equal(ReportExport.ColumnTotal, header[7]);

        var task = lines.Single(l => l[1] == "acme / Projekt / Zadanie");
        Assert.Equal("3", task[2]);
        Assert.Equal("tak", task[4]);
        Assert.Equal(1.0, double.Parse(task[5], CultureInfo.GetCultureInfo("pl-PL")));
        Assert.Equal(1.33, double.Parse(task[7], CultureInfo.GetCultureInfo("pl-PL")));

        var globex = lines.Single(l => l[1] == "globex");
        Assert.Equal("1,50", globex[7]);
        Assert.Equal("1,50", globex[8]);

        var unassigned = lines.Single(l => l[0] == "Nieprzypisane");
        Assert.Equal("0,50", unassigned[7]);
        Assert.Contains(lines, l => l[0] == "Prywatne");
        Assert.Contains(lines, l => l[0] == "Ignorowane");
        Assert.Equal(1 + report.TopicRows.Count + 3, lines.Count);
    }

    [Fact]
    public async Task Csv_quotes_fields_with_separators()
    {
        await _app.TopicAsync("klient; \"specjalny\"");
        var report = await BuildAsync();
        Assert.Empty(report.TopicRows);

        // Build a report that includes the topic through a manual entry.
        var topic = (await _app.Topics.GetAllAsync()).Single();
        await _app.Manual.CreateAsync(new ManualEntry { TopicId = topic.Id, StartUtc = L(Monday, 9), EndUtc = L(Monday, 10) });
        var text = Encoding.UTF8.GetString(ReportExport.ToCsv(await BuildAsync()));

        Assert.Contains("\"klient; \"\"specjalny\"\"\"", text);
    }

    [Fact]
    public async Task Xlsx_export_parses_back()
    {
        await SeedAsync();
        var report = await BuildAsync();

        var bytes = ReportExport.ToXlsx(report);

        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheet("Raport");
        Assert.Equal(ReportExport.ColumnPath, sheet.Cell(1, 2).GetString());
        Assert.Equal("2026-11-23", sheet.Cell(1, 6).GetString());
        Assert.Equal(ReportExport.ColumnTotal, sheet.Cell(1, 8).GetString());

        var rows = sheet.RowsUsed().Skip(1).ToList();
        Assert.Equal(report.TopicRows.Count + 3, rows.Count);
        var task = rows.Single(r => r.Cell(2).GetString() == "acme / Projekt / Zadanie");
        Assert.Equal(1.0, task.Cell(6).GetDouble());
        Assert.Equal(0.33, task.Cell(7).GetDouble());
        Assert.Equal(1.33, task.Cell(8).GetDouble());
        var unassigned = rows.Single(r => r.Cell(1).GetString() == "Nieprzypisane");
        Assert.Equal(0.5, unassigned.Cell(8).GetDouble());

        foreach (var cell in sheet.CellsUsed())
        {
            Assert.DoesNotContain(SecretSignal, cell.GetString());
        }

        Assert.Equal("Ważony (pierwszy plan + tło)", workbook.Worksheet("Parametry").Cell(3, 2).GetString());
    }

    [Fact]
    public async Task Export_query_parsing_uses_settings_defaults_and_rejects_bad_input()
    {
        await _app.Settings.SaveAsync(new TrackerSettings { DefaultMode = AllocationMode.Equal, RoundingMinutes = 6 });
        var good = new Microsoft.AspNetCore.Http.QueryCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
        {
            ["from"] = "2026-11-01",
            ["to"] = "2026-11-30",
        });
        var bad = new Microsoft.AspNetCore.Http.QueryCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
        {
            ["from"] = "2026-11-30",
            ["to"] = "2026-11-01",
        });
        var badMode = new Microsoft.AspNetCore.Http.QueryCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
        {
            ["from"] = "2026-11-01",
            ["to"] = "2026-11-02",
            ["mode"] = "99",
        });

        var request = await ReportEndpoints.ParseAsync(good, _app.Settings, default);

        Assert.NotNull(request);
        Assert.Equal(AllocationMode.Equal, request.Mode);
        Assert.Equal(6, request.Rounding.Minutes);
        Assert.Null(await ReportEndpoints.ParseAsync(bad, _app.Settings, default));
        Assert.Null(await ReportEndpoints.ParseAsync(badMode, _app.Settings, default));
        Assert.Equal("/export/report.csv?from=2026-11-01&to=2026-11-30&mode=Equal&round=6&up=false", ReportEndpoints.Url("csv", request));
    }
}

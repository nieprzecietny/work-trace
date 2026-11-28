using WorkTrace.Capture.Windows.Office;
using WorkTrace.Capture.Windows.Uia;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Tests.Office;

public class OfficeDocumentsTests
{
    [Theory]
    [InlineData("xlsx", "excel")]
    [InlineData(".XLSM", "excel")]
    [InlineData("csv", "excel")]
    [InlineData("docx", "winword")]
    [InlineData("rtf", "winword")]
    [InlineData("pptx", "powerpnt")]
    [InlineData("dotm", null)]
    [InlineData("xlam", null)]
    [InlineData("potx", null)]
    [InlineData("pdf", null)]
    [InlineData("txt", null)]
    [InlineData("", null)]
    public void AppForExtension_FiltersDocumentExtensions(string extension, string? expected) =>
        Assert.Equal(expected, OfficeDocuments.AppForExtension(extension));

    [Fact]
    public void TryParse_LocalAndUncPaths()
    {
        Assert.True(OfficeDocuments.TryParse(@"C:\Clients\Acme\Budget 2026.xlsx", out var local));
        Assert.Equal(@"C:\Clients\Acme\Budget 2026.xlsx", local.Location);
        Assert.True(local.IsPath);
        Assert.Equal("Budget 2026.xlsx", local.FileName);
        Assert.Equal("xlsx", local.Extension);
        Assert.Equal("excel", local.App);

        Assert.True(OfficeDocuments.TryParse(@"\\fileserver\globex\Offer.DOCX", out var unc));
        Assert.Equal("docx", unc.Extension);
        Assert.Equal("winword", unc.App);

        Assert.True(OfficeDocuments.TryParse("file:///C:/Clients/Acme/Deck%201.pptx", out var url));
        Assert.Equal(@"C:\Clients\Acme\Deck 1.pptx", url.Location);
    }

    [Fact]
    public void TryParse_CloudDocumentAndItemSuffix()
    {
        Assert.True(OfficeDocuments.TryParse("https://acme.sharepoint.example/sites/fin/Shared%20Documents/Q1%20plan.xlsx", out var cloud));
        Assert.False(cloud.IsPath);
        Assert.Equal("Q1 plan.xlsx", cloud.FileName);

        Assert.True(OfficeDocuments.TryParse(@"C:\Clients\Acme\Budget.xlsx!Sheet1", out var item));
        Assert.Equal(@"C:\Clients\Acme\Budget.xlsx", item.Location);
    }

    [Theory]
    [InlineData("!{00020400-0000-0000-C000-000000000046}")]
    [InlineData("!VisualStudio.DTE.17.0:1234")]
    [InlineData(@"C:\Clients\Acme\notes.txt")]
    [InlineData(@"C:\Clients\Acme\report.pdf")]
    [InlineData("clsid:00000000-0000-0000-0000-000000000000")]
    [InlineData("")]
    public void TryParse_RejectsNonDocuments(string displayName) =>
        Assert.False(OfficeDocuments.TryParse(displayName, out _));

    [Theory]
    [InlineData("Budget.xlsx - Excel", "Budget.xlsx", true)]
    [InlineData("Budget - Excel", "Budget.xlsx", true)]
    [InlineData("Budget.xlsx:2 - Excel", "Budget.xlsx", true)]
    [InlineData("budget.XLSX  -  Protected View - Excel", "Budget.xlsx", true)]
    [InlineData("Offer.docx [Compatibility Mode] - Word", "Offer.docx", true)]
    [InlineData("Offer [Tryb zgodności] - Word", "Offer.docx", true)]
    [InlineData("Budget 2026.xlsx - Excel", "Budget.xlsx", false)]
    [InlineData("Budgets.xlsx - Excel", "Budget.xlsx", false)]
    [InlineData("Book1 - Excel", "Budget.xlsx", false)]
    public void TitleShows_MatchesFileNameInWindowTitle(string title, string fileName, bool expected) =>
        Assert.Equal(expected, OfficeDocuments.TitleShows(title, fileName));

    [Theory]
    [InlineData("Budget.xlsx - Excel", "Budget.xlsx")]
    [InlineData("Budget.xlsx  -  Protected View - Excel", "Budget.xlsx")]
    [InlineData("Offer.docx [Compatibility Mode] - Word", "Offer.docx")]
    [InlineData("Deck - PowerPoint", "Deck")]
    [InlineData("Plan.xlsx - Microsoft Excel", "Plan.xlsx")]
    public void FileNameFromTitle_StripsApplicationAndState(string title, string expected) =>
        Assert.Equal(expected, OfficeDocuments.FileNameFromTitle(title));

    [Fact]
    public void BuildSignals_TiesDocumentsToWindowsAndFallsBack()
    {
        OfficeDocuments.TryParse(@"C:\Clients\Acme\Budget.xlsx", out var budget);
        OfficeDocuments.TryParse(@"C:\Clients\Acme\Budget 2026.xlsx", out var budget2026);
        OfficeDocuments.TryParse(@"\\fileserver\globex\Offer.docx", out var offer);
        TopLevelWindow[] windows =
        [
            new(101, "XLMAIN", "Budget 2026.xlsx - Excel", 1, "excel"),
            new(102, "XLMAIN", "Budget.xlsx - Excel", 1, "excel"),
            new(103, "OpusApp", "Unsaved notes - Word", 2, "winword"),
        ];

        var signals = OfficeCollector.BuildSignals([budget, budget2026, offer], windows);

        Assert.All(signals, signal => Assert.Equal(SignalSource.OfficeDoc, signal.Source));
        Assert.Equal((nint)102, signals.Single(s => s.Attributes.GetValueOrDefault(AttrKeys.Path) == budget.Location).WindowHandle);
        Assert.Equal((nint)101, signals.Single(s => s.Attributes.GetValueOrDefault(AttrKeys.Path) == budget2026.Location).WindowHandle);

        var presenceOnly = signals.Single(s => s.Attributes.GetValueOrDefault(AttrKeys.Path) == offer.Location);
        Assert.Equal((nint)0, presenceOnly.WindowHandle);
        Assert.Equal(@"\\fileserver\globex", presenceOnly.Attributes[AttrKeys.Share]);
        Assert.Equal("winword", presenceOnly.Process);

        var fallback = signals.Single(s => s.WindowHandle == 103);
        Assert.False(fallback.Attributes.ContainsKey(AttrKeys.Path));
        Assert.Equal("Unsaved notes", fallback.Attributes[AttrKeys.File]);
    }
}

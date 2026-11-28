using System.Globalization;
using Microsoft.Playwright;

namespace WorkTrace.E2E.Tests;

[Collection(DemoCollection.Name)]
[Trait("Category", "Live")]
public class ReportTests(DemoApp app)
{
    [Fact]
    public async Task Child_topics_are_indented_below_their_parent()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/raporty");

        var root = await PaddingLeftAsync(page.Locator("table.report tr.depth-0 td.sticky").First);
        var child = await PaddingLeftAsync(page.Locator("table.report tr.depth-1 td.sticky").First);

        Assert.True(child > root, $"A child row is indented {child}px, its parent {root}px.");
    }

    [Fact]
    public async Task Changing_the_allocation_mode_changes_the_totals()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/raporty");
        var mode = page.Locator("select").First;
        var weighted = await TotalsAsync(page);

        var options = await mode.Locator("option").AllAsync();
        Assert.Equal(4, options.Count);
        var seen = new HashSet<string> { weighted };
        foreach (var option in options.Skip(1))
        {
            await mode.SelectOptionAsync(new SelectOptionValue { Value = await option.GetAttributeAsync("value") });
            await page.WaitForTimeoutAsync(600);
            seen.Add(await TotalsAsync(page));
        }

        await DemoApp.ScreenshotAsync(page, "raporty-tryb");
        await DemoApp.AssertNoErrorUiAsync(page);
        Assert.True(seen.Count >= 3, "The four allocation modes should not all produce the same totals.");
    }

    [Theory]
    [InlineData("Eksport CSV", ".csv")]
    [InlineData("Eksport XLSX", ".xlsx")]
    public async Task The_export_downloads_a_file(string link, string extension)
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/raporty");

        var download = await page.RunAndWaitForDownloadAsync(() => page.GetByText(link, new PageGetByTextOptions { Exact = true }).ClickAsync());
        var path = Path.Combine(DemoApp.ScreenshotDirectory, "raport" + extension);
        await download.SaveAsAsync(path);

        Assert.EndsWith(extension, download.SuggestedFilename, StringComparison.OrdinalIgnoreCase);
        Assert.True(new FileInfo(path).Length > 200, "The export is unexpectedly small.");
    }

    private static async Task<double> PaddingLeftAsync(ILocator cell)
    {
        var value = await cell.EvaluateAsync<string>("element => getComputedStyle(element).paddingLeft");
        return double.Parse(value.Replace("px", ""), CultureInfo.InvariantCulture);
    }

    private static async Task<string> TotalsAsync(IPage page) =>
        string.Join("|", await page.Locator("table.report").First.Locator("tr").Last.Locator("td").AllInnerTextsAsync());
}

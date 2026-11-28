using Microsoft.Playwright;

namespace WorkTrace.E2E.Tests;

/// <summary>Off-computer work: the manual timer and entries added after the fact.</summary>
[Collection(DemoCollection.Name)]
[Trait("Category", "Live")]
public class ManualEntryTests(DemoApp app)
{
    [Fact]
    public async Task The_manual_timer_starts_shows_in_the_status_bar_and_stops_into_an_entry()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/wpisy");

        await page.Locator("select[aria-label=Temat]").SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await SetAsync(page.Locator("input[aria-label=Czynność]"), "lutowanie");
        await SetAsync(page.Locator("input[aria-label=Notatka]"), "płytka testowa e2e");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Start", Exact = true }).ClickAsync();

        await Assertions.Expect(page.Locator(".timer-running")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".statusbar .badge-timer")).ToContainTextAsync("lutowanie");
        await DemoApp.ScreenshotAsync(page, "wpisy-stoper-dziala");

        await page.Locator(".timer-card").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Zatrzymaj" }).ClickAsync();

        await Assertions.Expect(page.Locator(".timer-running")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".statusbar .badge-timer")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("table.grid tbody tr").Filter(new LocatorFilterOptions { HasText = "płytka testowa e2e" })).ToHaveCountAsync(1);
        await DemoApp.AssertNoErrorUiAsync(page);
    }

    [Fact]
    public async Task An_entry_added_after_the_fact_is_listed_edited_and_deleted()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/wpisy");

        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Dodaj wpis" }).ClickAsync();
        var editor = page.Locator(".editor");
        await editor.Locator("select").First.SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await SetAsync(editor.Locator("input[type=time]").Nth(0), "09:00");
        await SetAsync(editor.Locator("input[type=time]").Nth(1), "10:30");
        await SetAsync(editor.Locator("label.wide input"), "montaż obudowy e2e");
        await editor.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Zapisz" }).ClickAsync();

        var row = page.Locator("table.grid tbody tr").Filter(new LocatorFilterOptions { HasText = "montaż obudowy e2e" });
        await Assertions.Expect(row).ToHaveCountAsync(1);
        await Assertions.Expect(row).ToContainTextAsync("1:30");
        await DemoApp.ScreenshotAsync(page, "wpisy-po-fakcie");

        // Edit: extend to 11:00.
        await row.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Edytuj" }).ClickAsync();
        await SetAsync(page.Locator(".editor input[type=time]").Nth(1), "11:00");
        await page.Locator(".editor").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Zapisz" }).ClickAsync();
        await Assertions.Expect(row).ToContainTextAsync("2:00");

        // Delete needs a confirmation click.
        await row.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Usuń" }).ClickAsync();
        await row.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Potwierdź" }).ClickAsync();
        await Assertions.Expect(row).ToHaveCountAsync(0);
        await DemoApp.AssertNoErrorUiAsync(page);
    }

    /// <summary>Blazor binds on the change event, which a plain fill does not raise.</summary>
    private static async Task SetAsync(ILocator input, string value)
    {
        await input.FillAsync(value);
        await input.DispatchEventAsync("change");
    }
}

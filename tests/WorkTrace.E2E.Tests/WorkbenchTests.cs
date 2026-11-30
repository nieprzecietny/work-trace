using Microsoft.Playwright;

namespace WorkTrace.E2E.Tests;

/// <summary>The daily loop: today's timeline, triage, suggestions and gaps, on the demo data.</summary>
[Collection(DemoCollection.Name)]
[Trait("Category", "Live")]
public class WorkbenchTests(DemoApp app)
{
    [Fact]
    public async Task The_timeline_of_a_working_day_shows_lanes_and_reacts_to_the_mode()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/?dzien=" + LastWeekday().ToString("yyyy-MM-dd"));

        await Assertions.Expect(page.Locator(".timeline .tl-seg").First).ToBeVisibleAsync();
        Assert.True(await page.Locator(".timeline .tl-seg").CountAsync() >= 5, "A working day should have several slices.");
        Assert.True(await page.Locator("table.totals tbody tr").CountAsync() >= 3, "A working day should have several topics.");

        // Every slice must actually be positioned: a decimal comma in the style would leave it at 0 width.
        var width = await page.Locator(".timeline .tl-seg").First.EvaluateAsync<double>("element => element.getBoundingClientRect().width");
        Assert.True(width > 0, "Timeline slices have no width.");

        var before = string.Join("|", await page.Locator("table.totals tbody tr").AllInnerTextsAsync());
        await page.Locator("select[aria-label='Tryb podziału']").SelectOptionAsync(new SelectOptionValue { Index = 2 });
        await page.WaitForTimeoutAsync(700);
        var after = string.Join("|", await page.Locator("table.totals tbody tr").AllInnerTextsAsync());

        await DemoApp.ScreenshotAsync(page, "dzis-dzien-roboczy");
        await DemoApp.AssertNoErrorUiAsync(page);
        Assert.NotEqual(before, after);
    }

    [Fact]
    public async Task An_unknown_window_labelled_as_work_leaves_triage()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/do-oznaczenia");
        var row = page.Locator("table.triage tbody tr").Filter(new LocatorFilterOptions { HasText = "notatki.txt" });
        await Assertions.Expect(row).ToHaveCountAsync(1);

        await row.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Praca → temat…" }).ClickAsync();
        var panel = page.Locator("tr.panel");
        await panel.Locator("select.tp-select").SelectOptionAsync(new SelectOptionValue { Index = 2 });
        await SetAsync(panel.Locator("input.note"), "notatki do projektu e2e");
        await DemoApp.ScreenshotAsync(page, "do-oznaczenia-panel");
        await panel.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Zapisz" }).ClickAsync();

        await Assertions.Expect(page.Locator("table.triage tbody tr").Filter(new LocatorFilterOptions { HasText = "notatki.txt" })).ToHaveCountAsync(0);
        await DemoApp.AssertNoErrorUiAsync(page);
    }

    [Fact]
    public async Task A_tab_marked_private_disappears_and_leaves_a_privacy_rule()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/do-oznaczenia");
        var row = page.Locator("table.triage tbody tr").Filter(new LocatorFilterOptions { HasText = "news.example" });
        await Assertions.Expect(row).ToHaveCountAsync(1);

        // Under the title: where the tab is, with the article's identifier replaced.
        await Assertions.Expect(row.Locator(".address")).ToHaveTextAsync("news.example/kraj/artykul/{id}");
        await DemoApp.ScreenshotAsync(page, "do-oznaczenia-adres");

        await row.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Prywatne…" }).ClickAsync();
        var panel = page.Locator("tr.panel");
        await Assertions.Expect(panel.Locator("input[type=checkbox]")).ToBeCheckedAsync();
        await panel.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Oznacz jako prywatne" }).ClickAsync();

        await Assertions.Expect(page.GetByText("Wiadomości – news.example")).ToHaveCountAsync(0);

        await app.GotoAsync(page, "/reguly/prywatnosc");
        var rule = page.Locator("table tbody tr").Filter(new LocatorFilterOptions { HasText = "news.example" });
        await Assertions.Expect(rule).ToHaveCountAsync(1);
        await Assertions.Expect(rule).ToContainTextAsync("prywatne");
        await DemoApp.AssertNoErrorUiAsync(page);
    }

    [Fact]
    public async Task Accepting_a_suggestion_removes_it_from_the_list()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/sugestie");
        await DemoApp.ScreenshotAsync(page, "sugestie-przed");
        var accept = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Akceptuj", Exact = true });
        var create = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Utwórz regułę" });
        var pending = await accept.CountAsync() + await create.CountAsync();
        Assert.True(pending > 0, "The demo should have at least one pending suggestion.");

        if (await accept.CountAsync() > 0)
        {
            var before = await accept.CountAsync();
            await accept.First.ClickAsync();
            await Assertions.Expect(accept).ToHaveCountAsync(before - 1);
        }

        if (await create.CountAsync() > 0)
        {
            var before = await create.CountAsync();
            await create.First.ClickAsync();
            await Assertions.Expect(create).ToHaveCountAsync(before - 1);
        }

        await Assertions.Expect(page.Locator(".alert-ok")).ToBeVisibleAsync();
        await DemoApp.AssertNoErrorUiAsync(page);
    }

    [Fact]
    public async Task Gaps_are_assigned_with_one_click_or_partly_through_the_form()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/luki");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "30 dni" }).ClickAsync();
        await page.WaitForTimeoutAsync(700);
        var gaps = page.Locator("table.gaps").First.Locator("tbody tr:not(.panel)");
        var count = await gaps.CountAsync();
        Assert.True(count >= 3, $"The demo should have at least three gaps, found {count}.");

        // One click: a break.
        await gaps.First.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Przerwa" }).ClickAsync();
        await Assertions.Expect(gaps).ToHaveCountAsync(count - 1);

        // One click: continue the topic that was in the foreground before.
        var continued = page.Locator("table.gaps").First.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { NameRegex = new System.Text.RegularExpressions.Regex("^Kontynuowałem") });
        await continued.First.ClickAsync();
        await Assertions.Expect(gaps).ToHaveCountAsync(count - 2);

        // The form: another topic, activity and note for the whole gap.
        await gaps.First.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Inny temat…" }).ClickAsync();
        var panel = page.Locator("tr.panel");
        await panel.Locator("select.tp-select").SelectOptionAsync(new SelectOptionValue { Index = 3 });
        await SetAsync(panel.Locator("label").Filter(new LocatorFilterOptions { HasText = "Czynność" }).Locator("input"), "lutowanie");
        await SetAsync(panel.Locator("input.note"), "naprawa zasilacza e2e");
        await DemoApp.ScreenshotAsync(page, "luki-formularz");
        await panel.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Zapisz" }).ClickAsync();
        await Assertions.Expect(gaps).ToHaveCountAsync(count - 3);
        await DemoApp.AssertNoErrorUiAsync(page);
    }

    private static DateOnly LastWeekday()
    {
        var day = DateOnly.FromDateTime(DateTime.Now).AddDays(-1);
        while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            day = day.AddDays(-1);
        }

        return day;
    }

    private static async Task SetAsync(ILocator input, string value)
    {
        await input.FillAsync(value);
        await input.DispatchEventAsync("change");
    }
}

using Microsoft.Playwright;

namespace WorkTrace.E2E.Tests;

/// <summary>Topics, rules and settings: the forms save and the result shows up.</summary>
[Collection(DemoCollection.Name)]
[Trait("Category", "Live")]
public class ConfigurationTests(DemoApp app)
{
    [Fact]
    public async Task A_new_topic_is_created_edited_and_archived()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/tematy");

        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Nowy temat główny" }).ClickAsync();
        var editor = page.Locator(".editor");
        await SetAsync(editor.Locator("label").Filter(new LocatorFilterOptions { HasText = "Nazwa" }).Locator("input"), "umbrella e2e");
        await SetAsync(editor.Locator("label").Filter(new LocatorFilterOptions { HasText = "Kod" }).Locator("input"), "UMB");
        await SetAsync(editor.Locator("input[type=number]"), "45");
        await editor.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Zapisz" }).ClickAsync();

        var row = page.Locator("table tbody tr").Filter(new LocatorFilterOptions { HasText = "umbrella e2e" });
        await Assertions.Expect(row).ToHaveCountAsync(1);
        await Assertions.Expect(row).ToContainTextAsync("UMB");
        await Assertions.Expect(row).ToContainTextAsync("45");

        await row.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "+ podtemat" }).ClickAsync();
        await SetAsync(page.Locator(".editor label").Filter(new LocatorFilterOptions { HasText = "Nazwa" }).Locator("input"), "podtemat e2e");
        await page.Locator(".editor").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Zapisz" }).ClickAsync();
        await Assertions.Expect(page.Locator("table tbody tr").Filter(new LocatorFilterOptions { HasText = "podtemat e2e" })).ToHaveCountAsync(1);
        await DemoApp.ScreenshotAsync(page, "tematy-nowy");

        await page.Locator("table tbody tr").Filter(new LocatorFilterOptions { HasText = "podtemat e2e" })
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Archiwizuj" }).ClickAsync();
        await Assertions.Expect(page.Locator("table tbody tr").Filter(new LocatorFilterOptions { HasText = "podtemat e2e" })).ToHaveCountAsync(0);
        await DemoApp.AssertNoErrorUiAsync(page);
    }

    [Fact]
    public async Task A_topic_rule_is_created_and_can_be_switched_off()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/reguly");

        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Nowa reguła" }).ClickAsync();
        var editor = page.Locator(".editor");
        await editor.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Zapisz" }).ClickAsync();
        await Assertions.Expect(page.Locator(".alert-error")).ToBeVisibleAsync();

        await editor.Locator("label").Filter(new LocatorFilterOptions { HasText = "Temat" }).Locator("select").SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await SetAsync(editor.Locator("label").Filter(new LocatorFilterOptions { HasText = "Wzorzec" }).Locator("input"), "srv-e2e.acme.example");
        await SetAsync(editor.Locator("label").Filter(new LocatorFilterOptions { HasText = "Notatka" }).Locator("input"), "reguła e2e");
        await DemoApp.ScreenshotAsync(page, "reguly-nowa");
        await editor.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Zapisz" }).ClickAsync();

        var row = page.Locator("table tbody tr").Filter(new LocatorFilterOptions { HasText = "srv-e2e.acme.example" });
        await Assertions.Expect(row).ToHaveCountAsync(1);

        var toggle = row.Locator("input[type=checkbox]");
        await Assertions.Expect(toggle).ToBeCheckedAsync();
        await toggle.ClickAsync();
        await Assertions.Expect(toggle).Not.ToBeCheckedAsync();
        await DemoApp.AssertNoErrorUiAsync(page);
    }

    [Fact]
    public async Task Builtin_privacy_lists_show_as_categories_until_one_is_unfolded()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/reguly/prywatnosc");

        var groups = page.Locator("table.rule-groups > tbody > tr.group");
        await Assertions.Expect(groups).ToHaveCountAsync(8);
        var adult = groups.Filter(new LocatorFilterOptions { HasText = "Treści dla dorosłych" });
        await Assertions.Expect(adult).ToHaveCountAsync(1);
        await Assertions.Expect(adult).ToContainTextAsync("prywatne");

        // Folded: no entry of a builtin list is on the page, only the categories and their counts.
        await Assertions.Expect(page.Locator("table.rule-groups code")).ToHaveCountAsync(0);
        var text = await page.Locator("body").InnerTextAsync();
        foreach (var entry in new[] { "mbank.pl", "facebook.com", "tinder.com", "netflix.com" })
        {
            Assert.DoesNotContain(entry, text, StringComparison.OrdinalIgnoreCase);
        }

        await DemoApp.ScreenshotAsync(page, "reguly-prywatnosc-kategorie");

        // Unfolding one category shows its entries; the others stay folded.
        var entertainment = groups.Filter(new LocatorFilterOptions { HasText = "Rozrywka" });
        await entertainment.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Pokaż" }).ClickAsync();
        var entries = page.Locator("table.rule-groups tr.group-rules code");
        await Assertions.Expect(entries).ToHaveCountAsync(4);
        await Assertions.Expect(page.Locator("table.rule-groups tr.group-rules")).ToContainTextAsync("netflix.com");
        Assert.DoesNotContain("mbank.pl", await page.Locator("body").InnerTextAsync(), StringComparison.OrdinalIgnoreCase);
        await DemoApp.ScreenshotAsync(page, "reguly-prywatnosc-rozwinieta");

        // The whole category is switched off (with a confirmation) and on again.
        var enabled = entertainment.Locator("td.num").Nth(1);
        await Assertions.Expect(enabled).ToHaveTextAsync("4");
        await entertainment.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Wyłącz wszystkie" }).ClickAsync();
        await entertainment.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Potwierdź wyłączenie" }).ClickAsync();
        await Assertions.Expect(enabled).ToHaveTextAsync("0");
        await entertainment.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Włącz wszystkie" }).ClickAsync();
        await Assertions.Expect(enabled).ToHaveTextAsync("4");

        await entertainment.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Zwiń" }).ClickAsync();
        await Assertions.Expect(entries).ToHaveCountAsync(0);
        await DemoApp.AssertNoErrorUiAsync(page);
    }

    [Fact]
    public async Task Settings_are_saved_and_survive_a_reload()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/ustawienia");
        var weight = page.Locator("label").Filter(new LocatorFilterOptions { HasText = "Waga pierwszego planu" }).Locator("input");
        var decay = page.Locator("label").Filter(new LocatorFilterOptions { HasText = "Zanik wątku w tle" }).Locator("input");
        Assert.Equal("70", await weight.InputValueAsync());

        await SetAsync(weight, "65");
        await SetAsync(decay, "20");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Zapisz ustawienia" }).ClickAsync();
        await Assertions.Expect(page.Locator(".alert-ok")).ToBeVisibleAsync();

        await app.GotoAsync(page, "/ustawienia");
        Assert.Equal("65", await weight.InputValueAsync());
        Assert.Equal("20", await decay.InputValueAsync());
        await DemoApp.ScreenshotAsync(page, "ustawienia-zapisane");

        // Put the defaults back so other tests see the standard split.
        await SetAsync(weight, "70");
        await SetAsync(decay, "15");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Zapisz ustawienia" }).ClickAsync();
        await Assertions.Expect(page.Locator(".alert-ok")).ToBeVisibleAsync();
        await DemoApp.AssertNoErrorUiAsync(page);
    }

    [Fact]
    public async Task The_version_and_the_build_are_shown_on_every_page_and_in_full_in_the_settings()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/");

        // At the foot of the navigation, on every page.
        var foot = page.Locator(".sidebar .nav-about");
        await Assertions.Expect(foot).ToContainTextAsync(new System.Text.RegularExpressions.Regex(@"wersja \d+\.\d+\.\d+"));
        await Assertions.Expect(foot).ToContainTextAsync("kompilacja");

        await app.GotoAsync(page, "/ustawienia");
        var about = page.Locator("section.about");
        await about.ScrollIntoViewIfNeededAsync();
        await Assertions.Expect(about.Locator("h2")).ToHaveTextAsync("O programie");
        await Assertions.Expect(about).ToContainTextAsync(new System.Text.RegularExpressions.Regex(@"Wersja: \d+\.\d+\.\d+"));
        await Assertions.Expect(about).ToContainTextAsync("Kompilacja:");
        await Assertions.Expect(about).ToContainTextAsync("Środowisko: .NET");
        // The foot and the section say the same version.
        var version = System.Text.RegularExpressions.Regex.Match(await foot.InnerTextAsync(), @"\d+\.\d+\.\d+").Value;
        await Assertions.Expect(about).ToContainTextAsync("Wersja: " + version);

        // The update check: a button and a link to the download page that gives the dashboard's address away to nobody.
        var download = about.GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Strona pobierania" });
        await Assertions.Expect(download).ToHaveAttributeAsync("href", "https://github.com/nieprzecietny/work-trace/releases/latest");
        await Assertions.Expect(download).ToHaveAttributeAsync("rel", "noopener noreferrer");
        await Assertions.Expect(download).ToHaveAttributeAsync("target", "_blank");
        // The demo never connects: the button answers without asking anybody.
        await about.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Sprawdź, czy jest nowsza wersja" }).ClickAsync();
        await Assertions.Expect(about.Locator(".update-result")).ToContainTextAsync("Tryb demo nie łączy się z siecią.");
        await about.ScreenshotAsync(new LocatorScreenshotOptions { Path = Path.Combine(DemoApp.ScreenshotDirectory, "ustawienia-o-programie.png") });
        await DemoApp.ScreenshotAsync(page, "o-programie-stopka");
        await DemoApp.AssertNoErrorUiAsync(page);
    }

    [Fact]
    public async Task The_console_folder_switch_applies_at_once_and_shows_the_powershell_snippet()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/ustawienia");
        var card = page.Locator("section.consoles");
        var toggle = card.Locator("input[type=checkbox]");
        await Assertions.Expect(toggle).Not.ToBeCheckedAsync();
        await Assertions.Expect(card.Locator("pre.snippet")).ToContainTextAsync("WindowTitle");

        // Demo mode only remembers the switch; the user's environment is not touched.
        await toggle.ClickAsync();
        await Assertions.Expect(toggle).ToBeCheckedAsync();
        await Assertions.Expect(card.Locator(".alert-ok")).ToContainTextAsync("Włączono");
        await DemoApp.ScreenshotAsync(page, "ustawienia-konsole");

        await toggle.ClickAsync();
        await Assertions.Expect(toggle).Not.ToBeCheckedAsync();
        await Assertions.Expect(card.Locator(".alert-ok")).ToContainTextAsync("Wyłączono");
        await DemoApp.AssertNoErrorUiAsync(page);
    }

    private static async Task SetAsync(ILocator input, string value)
    {
        await input.FillAsync(value);
        await input.DispatchEventAsync("change");
    }
}

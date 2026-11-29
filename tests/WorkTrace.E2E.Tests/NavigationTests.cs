using Microsoft.Playwright;

namespace WorkTrace.E2E.Tests;

[Collection(DemoCollection.Name)]
[Trait("Category", "Live")]
public class NavigationTests(DemoApp app)
{
    public static TheoryData<string, string> Pages => new()
    {
        { "/", "dzis" },
        { "/do-oznaczenia", "do-oznaczenia" },
        { "/sugestie", "sugestie" },
        { "/luki", "luki" },
        { "/wpisy", "wpisy" },
        { "/raporty", "raporty" },
        { "/tematy", "tematy" },
        { "/reguly", "reguly" },
        { "/reguly/prywatnosc", "reguly-prywatnosc" },
        { "/ustawienia", "ustawienia" },
    };

    [Theory]
    [MemberData(nameof(Pages))]
    public async Task Every_page_renders_and_becomes_interactive(string path, string name)
    {
        var page = await app.NewPageAsync();
        var consoleErrors = new List<string>();
        page.Console += (_, message) =>
        {
            if (message.Type == "error")
            {
                consoleErrors.Add(message.Text);
            }
        };

        var response = await page.GotoAsync(app.BaseUrl + path);
        await DemoApp.ReadyAsync(page);
        await DemoApp.ScreenshotAsync(page, name);

        Assert.Equal(200, response!.Status);
        await DemoApp.AssertNoErrorUiAsync(page);
        Assert.Empty(consoleErrors);
        Assert.True(await page.Locator("main, .content, article").First.IsVisibleAsync());
    }

    [Fact]
    public async Task The_link_from_the_gap_prompt_signs_in_and_lands_on_the_gaps_page()
    {
        var context = await app.NewContextAsync();
        var page = await context.NewPageAsync();

        await page.GotoAsync($"{app.BaseUrl}/auth?token={app.Token}&to=%2Fluki");
        await DemoApp.ReadyAsync(page);

        Assert.Equal(app.BaseUrl + "/luki", page.Url);
        await DemoApp.AssertNoErrorUiAsync(page);
        Assert.True(await page.GetByRole(AriaRole.Heading, new() { Name = "Luki" }).First.IsVisibleAsync());
    }

    [Fact]
    public async Task A_landing_page_outside_the_dashboard_is_ignored()
    {
        var context = await app.NewContextAsync();
        var page = await context.NewPageAsync();

        await page.GotoAsync($"{app.BaseUrl}/auth?token={app.Token}&to=%2F%2Fexample.invalid");
        await DemoApp.ReadyAsync(page);

        Assert.Equal(app.BaseUrl + "/", page.Url);
    }

    [Fact]
    public async Task Without_the_cookie_the_dashboard_answers_401()
    {
        using var playwright = await Playwright.CreateAsync();
        var request = await playwright.APIRequest.NewContextAsync();

        var response = await request.GetAsync(app.BaseUrl + "/raporty");

        Assert.Equal(401, response.Status);
    }
}

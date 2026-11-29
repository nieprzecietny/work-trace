using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace WorkTrace.E2E.Tests;

/// <summary>
/// The MCP endpoint end to end: the user switches it on in the settings, an MCP client connects with the key shown
/// there, and each level works only while its switch is on. Demo data only.
/// </summary>
[Collection(DemoCollection.Name)]
[Trait("Category", "Live")]
public partial class McpTests(DemoApp app)
{
    [Fact]
    public async Task An_assistant_gets_only_what_the_switches_in_the_settings_allow()
    {
        var page = await app.NewPageAsync();
        await app.GotoAsync(page, "/ustawienia");
        var card = page.Locator("section.mcp");
        var switches = card.Locator("label.check input[type=checkbox]");
        var (enable, details, actions) = (switches.Nth(0), switches.Nth(1), switches.Nth(2));

        // Off by default: nothing to copy, the other switches are inert, and the endpoint refuses a caller without the key.
        await Assertions.Expect(enable).Not.ToBeCheckedAsync();
        await Assertions.Expect(details).ToBeDisabledAsync();
        await Assertions.Expect(card.Locator("pre.snippet")).ToHaveCountAsync(0);
        using (var http = new HttpClient())
        {
            var refused = await http.PostAsync(app.BaseUrl + "/mcp", new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(401, (int)refused.StatusCode);
        }

        // Switched on: the command for the assistant appears, with the key hidden until asked for.
        await enable.CheckAsync();
        var snippet = card.Locator("pre.snippet");
        await Assertions.Expect(snippet).ToContainTextAsync("claude mcp add --transport http");
        Assert.DoesNotMatch(KeyPattern(), await snippet.InnerTextAsync());
        await card.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Pokaż klucz" }).ClickAsync();
        await Assertions.Expect(snippet).ToContainTextAsync(KeyPattern());
        var command = KeyPattern().Match(await snippet.InnerTextAsync());
        var (url, key) = (command.Groups["url"].Value, command.Groups["key"].Value);
        Assert.Equal(app.BaseUrl + "/mcp", url);

        await using var client = await ConnectAsync(url, key);
        var tools = await client.ListToolsAsync();
        Assert.Contains(tools, tool => tool.Name == "get_time_report");
        Assert.Contains(tools, tool => tool.Name == "start_timer");
        Assert.Equal(13, tools.Count);

        // Reading: hours per topic for a working day of the demo.
        var day = LastWeekday().ToString("yyyy-MM-dd");
        var report = await CallAsync(client, "get_time_report", new() { ["from"] = day, ["to"] = day });
        Assert.NotEqual(true, report.Result.IsError);
        var topics = report.Json.GetProperty("topics").EnumerateArray().ToList();
        Assert.True(topics.Count >= 3, "The demo day should have several topics.");
        Assert.True(report.Json.GetProperty("total_hours").GetDouble() > 0);
        Assert.False(report.Json.TryGetProperty("private_hours", out _));
        var topicId = topics[0].GetProperty("topic_id").GetInt64();

        var status = await CallAsync(client, "get_status", []);
        Assert.False(status.Json.GetProperty("access").GetProperty("details").GetBoolean());
        Assert.False(status.Json.GetProperty("access").GetProperty("actions").GetBoolean());

        // Details and actions are refused with a message that says where the switch is.
        var noDetails = await client.CallToolAsync("get_topic_activity", new Dictionary<string, object?> { ["topic_id"] = topicId, ["from"] = day });
        Assert.True(noDetails.IsError);
        Assert.Contains("Details are switched off", Text(noDetails));
        var noActions = await client.CallToolAsync("start_timer", new Dictionary<string, object?> { ["topic_id"] = topicId });
        Assert.True(noActions.IsError);
        Assert.Contains("Actions are switched off", Text(noActions));

        // The details switch opens the detail tool; actions stay closed.
        await details.CheckAsync();
        await Assertions.Expect(details).ToBeCheckedAsync();
        var activity = await CallAsync(client, "get_topic_activity", new() { ["topic_id"] = topicId, ["from"] = day });
        Assert.NotEqual(true, activity.Result.IsError);
        Assert.Equal(JsonValueKind.Array, activity.Json.GetProperty("signals").ValueKind);
        Assert.True((await client.CallToolAsync("start_timer", new Dictionary<string, object?> { ["topic_id"] = topicId })).IsError);

        // The actions switch lets the assistant run the timer, and the dashboard shows it.
        await actions.CheckAsync();
        await Assertions.Expect(actions).ToBeCheckedAsync();
        var started = await CallAsync(client, "start_timer", new() { ["topic_id"] = topicId, ["note"] = "test e2e" });
        Assert.NotEqual(true, started.Result.IsError);
        Assert.True(started.Json.GetProperty("started").GetProperty("running").GetBoolean());
        await Assertions.Expect(page.Locator(".badge-timer")).ToBeVisibleAsync();
        var stopped = await CallAsync(client, "stop_timer", []);
        Assert.Equal(topicId, stopped.Json.GetProperty("stopped").GetProperty("topic_id").GetInt64());
        await Assertions.Expect(page.Locator(".badge-timer")).ToHaveCountAsync(0);

        // What the assistant asked for is listed on the page, refusals included.
        var calls = card.Locator("table.mcp-calls tbody tr");
        await Assertions.Expect(calls.Filter(new LocatorFilterOptions { HasText = "get_time_report" })).ToHaveCountAsync(1);
        await Assertions.Expect(calls.Filter(new LocatorFilterOptions { HasText = "odmowa" }).First).ToBeVisibleAsync();
        await Assertions.Expect(calls.Filter(new LocatorFilterOptions { HasText = "start stopera" })).ToHaveCountAsync(1);
        await card.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Ukryj klucz" }).ClickAsync();
        await DemoApp.ScreenshotAsync(page, "ustawienia-mcp");

        // Switched off again: the same client, with the same key, is turned away.
        await actions.UncheckAsync();
        await details.UncheckAsync();
        await enable.UncheckAsync();
        await Assertions.Expect(card.Locator("pre.snippet")).ToHaveCountAsync(0);
        await Assert.ThrowsAnyAsync<Exception>(async () => await client.CallToolAsync("get_status", new Dictionary<string, object?>()));
        await DemoApp.AssertNoErrorUiAsync(page);
    }

    [Fact]
    public async Task A_wrong_key_does_not_connect()
    {
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var client = await ConnectAsync(app.BaseUrl + "/mcp", "not-the-key");
            await client.ListToolsAsync();
        });
    }

    private static Task<McpClient> ConnectAsync(string url, string key) =>
        McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(url),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key },
        }));

    private static async Task<(CallToolResult Result, JsonElement Json)> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        var result = await client.CallToolAsync(tool, arguments);
        var text = Text(result);
        Assert.False(result.IsError == true, $"{tool} failed: {text}");
        return (result, JsonDocument.Parse(text).RootElement);
    }

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static DateOnly LastWeekday()
    {
        var day = DateOnly.FromDateTime(DateTime.Now).AddDays(-1);
        while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            day = day.AddDays(-1);
        }

        return day;
    }

    [GeneratedRegex(@"worktrace (?<url>http://127\.0\.0\.1:\d+/mcp) --header ""Authorization: Bearer (?<key>[A-Za-z0-9_-]{32,})""")]
    private static partial Regex KeyPattern();
}

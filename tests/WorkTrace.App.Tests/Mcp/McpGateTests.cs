using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using WorkTrace.App.Hosting;
using WorkTrace.App.Mcp;
using WorkTrace.App.Runtime;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests.Mcp;

/// <summary>The MCP endpoint is opened by its own key and the user's switch, never by the dashboard cookie.</summary>
public sealed class McpGateTests : IDisposable
{
    private const int Port = 51234;
    private readonly TestApp _app = new(new DateTimeOffset(2026, 11, 23, 9, 0, 0, TimeSpan.Zero));
    private readonly DashboardEndpoint _endpoint = new("dashboard-token", Port);
    private readonly McpAccess _access;

    public McpGateTests()
    {
        _access = new McpAccess(_app.Services.GetRequiredService<DatabaseMaintenance>(), _app.Settings, _endpoint);
    }

    public void Dispose() => _app.Dispose();

    private async Task<(DefaultHttpContext Context, bool NextCalled, string Body)> InvokeAsync(
        string path = "/mcp", string? bearer = null, string host = "127.0.0.1:51234", string? origin = null, string? cookie = null)
    {
        var nextCalled = false;
        var middleware = new DashboardSecurityMiddleware(_ => { nextCalled = true; return Task.CompletedTask; }, _endpoint, _access);
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = path;
        context.Request.Host = new HostString(host);
        if (bearer is not null)
        {
            context.Request.Headers.Authorization = "Bearer " + bearer;
        }

        if (origin is not null)
        {
            context.Request.Headers.Origin = origin;
        }

        if (cookie is not null)
        {
            context.Request.Headers.Cookie = $"{DashboardEndpoint.CookieName}={cookie}";
        }

        var body = new MemoryStream();
        context.Response.Body = body;
        await middleware.InvokeAsync(context);
        return (context, nextCalled, System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }

    private Task EnableAsync() => _app.Settings.SaveAsync(new TrackerSettings { McpEnabled = true });

    [Fact]
    public async Task Without_the_key_the_endpoint_answers_401_whether_it_is_switched_on_or_not()
    {
        var (off, offNext, _) = await InvokeAsync();
        await EnableAsync();
        var (on, onNext, _) = await InvokeAsync();
        var (wrong, wrongNext, _) = await InvokeAsync(bearer: "not-the-key");

        Assert.All(new[] { off, on, wrong }, context => Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode));
        Assert.False(offNext || onNext || wrongNext);
        Assert.Equal("Bearer", off.Response.Headers.WWWAuthenticate.ToString());
    }

    [Fact]
    public async Task With_the_key_but_switched_off_it_answers_403_and_says_where_to_switch_it_on()
    {
        var (context, next, body) = await InvokeAsync(bearer: _access.Token);

        Assert.False(next);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Contains("Ustawienia", body);
    }

    [Fact]
    public async Task With_the_key_and_switched_on_the_request_goes_through()
    {
        await EnableAsync();

        var (context, next, _) = await InvokeAsync(bearer: _access.Token);
        var (sub, subNext, _) = await InvokeAsync("/mcp/anything", bearer: _access.Token);

        Assert.True(next);
        Assert.True(subNext);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, sub.Response.StatusCode);
    }

    [Fact]
    public async Task The_dashboard_cookie_and_the_dashboard_token_do_not_open_it()
    {
        await EnableAsync();

        var (cookie, cookieNext, _) = await InvokeAsync(cookie: _endpoint.CookieValue);
        var (token, tokenNext, _) = await InvokeAsync(bearer: _endpoint.Token);

        Assert.False(cookieNext || tokenNext);
        Assert.Equal(StatusCodes.Status401Unauthorized, cookie.Response.StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, token.Response.StatusCode);
    }

    [Fact]
    public async Task The_key_does_not_open_the_dashboard()
    {
        await EnableAsync();

        var (context, next, _) = await InvokeAsync("/raporty", bearer: _access.Token);
        var (lookalike, lookalikeNext, _) = await InvokeAsync("/mcpx", bearer: _access.Token);

        Assert.False(next || lookalikeNext);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, lookalike.Response.StatusCode);
    }

    [Theory]
    [InlineData("evil.example:51234", null, StatusCodes.Status400BadRequest)]
    [InlineData("127.0.0.1:9999", null, StatusCodes.Status400BadRequest)]
    [InlineData("127.0.0.1:51234", "http://evil.example", StatusCodes.Status403Forbidden)]
    public async Task A_page_in_a_browser_cannot_reach_it_even_with_the_key(string host, string? origin, int expected)
    {
        await EnableAsync();

        var (context, next, _) = await InvokeAsync(bearer: _access.Token, host: host, origin: origin);

        Assert.False(next);
        Assert.Equal(expected, context.Response.StatusCode);
    }

    [Fact]
    public void The_key_survives_a_restart_and_a_new_one_locks_the_old_one_out()
    {
        var first = _access.Token;
        var restarted = new McpAccess(_app.Services.GetRequiredService<DatabaseMaintenance>(), _app.Settings, _endpoint);

        Assert.True(first.Length >= 32);
        Assert.NotEqual(_endpoint.Token, first);
        Assert.Equal(first, restarted.Token);

        var replaced = _access.RegenerateToken();

        Assert.NotEqual(first, replaced);
        Assert.False(_access.IsValidToken(first));
        Assert.True(_access.IsValidToken(replaced));
        Assert.False(_access.IsValidToken(null));
        Assert.False(_access.IsValidToken(""));
    }

    [Fact]
    public async Task Details_and_actions_mean_nothing_while_the_endpoint_is_off()
    {
        await _app.Settings.SaveAsync(new TrackerSettings { McpEnabled = false, McpDetails = true, McpActions = true });
        Assert.Equal(new McpPermissions(false, false, false), await _access.GetPermissionsAsync());

        await _app.Settings.SaveAsync(new TrackerSettings { McpEnabled = true, McpDetails = true });
        Assert.Equal(new McpPermissions(true, true, false), await _access.GetPermissionsAsync());

        Assert.Equal(new McpPermissions(false, false, false), new McpPermissions(new TrackerSettings().McpEnabled, new TrackerSettings().McpDetails, new TrackerSettings().McpActions));
        Assert.Equal($"http://127.0.0.1:{Port}/mcp", _access.Url);
    }
}

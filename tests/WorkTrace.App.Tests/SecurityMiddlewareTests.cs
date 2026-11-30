using Microsoft.AspNetCore.Http;
using WorkTrace.App.Hosting;

namespace WorkTrace.App.Tests;

public sealed class SecurityMiddlewareTests
{
    private const int Port = 51234;
    private readonly DashboardEndpoint _endpoint = new("secret-token", Port);

    private async Task<(DefaultHttpContext Context, bool NextCalled, string Body)> InvokeAsync(
        string path, string? query = null, string host = "127.0.0.1:51234", string? origin = null, string? cookie = null)
    {
        var nextCalled = false;
        var middleware = new DashboardSecurityMiddleware(_ => { nextCalled = true; return Task.CompletedTask; }, _endpoint);
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Request.QueryString = query is null ? QueryString.Empty : new QueryString(query);
        context.Request.Host = new HostString(host);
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

    [Fact]
    public async Task Missing_cookie_gets_401_with_the_tray_hint()
    {
        var (context, next, body) = await InvokeAsync("/tematy");

        Assert.False(next);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.Contains(DashboardSecurityMiddleware.HintMarker, body);
    }

    [Fact]
    public async Task Blazor_hub_and_static_files_need_the_cookie_too()
    {
        foreach (var path in new[] { "/_blazor/negotiate", "/_framework/blazor.web.js", "/export/report.csv" })
        {
            var (context, next, _) = await InvokeAsync(path);
            Assert.False(next);
            Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        }
    }

    [Fact]
    public async Task Token_exchange_sets_a_strict_httponly_cookie_and_redirects_home()
    {
        var (context, next, _) = await InvokeAsync("/auth", "?token=secret-token");

        Assert.False(next);
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.Equal("/", context.Response.Headers.Location.ToString());
        var setCookie = context.Response.Headers.SetCookie.ToString();
        Assert.Contains($"{DashboardEndpoint.CookieName}={_endpoint.CookieValue}", setCookie);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret-token", setCookie);
    }

    [Fact]
    public async Task Token_exchange_can_land_on_a_page_of_the_dashboard()
    {
        var (context, next, _) = await InvokeAsync("/auth", "?token=secret-token&to=%2Fluki");

        Assert.False(next);
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.Equal("/luki", context.Response.Headers.Location.ToString());
        Assert.Contains($"{DashboardEndpoint.CookieName}={_endpoint.CookieValue}", context.Response.Headers.SetCookie.ToString());
    }

    [Theory]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("https://evil.example/")]
    [InlineData("evil.example")]
    [InlineData("/luki/../x")]
    [InlineData("/luki?x=1")]
    [InlineData("/luki#x")]
    [InlineData("/Luki")]
    [InlineData("/lu ki")]
    [InlineData("/%2f%2fevil.example")]
    [InlineData("")]
    public async Task Token_exchange_never_redirects_out_of_the_dashboard(string target)
    {
        var (context, _, _) = await InvokeAsync("/auth", "?token=secret-token&to=" + Uri.EscapeDataString(target));

        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.Equal("/", context.Response.Headers.Location.ToString());
    }

    [Fact]
    public async Task A_landing_page_does_not_help_without_the_token()
    {
        var (context, next, _) = await InvokeAsync("/auth", "?token=wrong&to=%2Fluki");

        Assert.False(next);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.Empty(context.Response.Headers.SetCookie.ToString());
        Assert.Empty(context.Response.Headers.Location.ToString());
    }

    [Fact]
    public void The_tray_link_to_a_page_carries_the_token_and_only_a_local_page()
    {
        Assert.Equal($"http://127.0.0.1:{Port}/auth?token=secret-token&to=%2Fluki", _endpoint.AuthUrlFor(DashboardEndpoint.GapsPage));
        Assert.Equal(_endpoint.AuthUrl, _endpoint.AuthUrlFor("/"));
        Assert.Equal(_endpoint.AuthUrl, _endpoint.AuthUrlFor("//evil.example"));
        Assert.Equal(_endpoint.AuthUrl, _endpoint.AuthUrlFor("https://evil.example"));
        Assert.True(DashboardEndpoint.IsLocalPage("/do-oznaczenia"));
        Assert.False(DashboardEndpoint.IsLocalPage(null));
        Assert.False(DashboardEndpoint.IsLocalPage("/" + new string('a', 64)));
    }

    [Fact]
    public async Task Wrong_token_is_rejected_without_a_cookie()
    {
        var (context, next, _) = await InvokeAsync("/auth", "?token=wrong");

        Assert.False(next);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.Empty(context.Response.Headers.SetCookie.ToString());
    }

    [Fact]
    public async Task Valid_cookie_passes_through()
    {
        var (context, next, _) = await InvokeAsync("/tematy", cookie: _endpoint.CookieValue);

        Assert.True(next);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task Forged_cookie_is_rejected()
    {
        var (context, next, _) = await InvokeAsync("/tematy", cookie: "secret-token");

        Assert.False(next);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("evil.example:51234")]
    [InlineData("127.0.0.1:9999")]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.1.evil.example:51234")]
    public async Task Wrong_host_is_rejected_even_with_a_valid_cookie(string host)
    {
        var (context, next, _) = await InvokeAsync("/tematy", host: host, cookie: _endpoint.CookieValue);

        Assert.False(next);
        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
    }

    [Fact]
    public async Task Localhost_with_the_right_port_is_accepted()
    {
        var (_, next, _) = await InvokeAsync("/", host: "localhost:51234", cookie: _endpoint.CookieValue);

        Assert.True(next);
    }

    [Theory]
    [InlineData("http://evil.example")]
    [InlineData("null")]
    [InlineData("http://127.0.0.1:9999")]
    [InlineData("https://127.0.0.1:51234")]
    [InlineData("http://localhost:51234")]
    public async Task Foreign_origin_is_rejected_even_with_a_valid_cookie(string origin)
    {
        var (context, next, _) = await InvokeAsync("/_blazor", origin: origin, cookie: _endpoint.CookieValue);

        Assert.False(next);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Fact]
    public async Task Own_origin_is_accepted()
    {
        var (_, next, _) = await InvokeAsync("/_blazor", origin: "http://127.0.0.1:51234", cookie: _endpoint.CookieValue);

        Assert.True(next);
    }

    [Fact]
    public async Task Token_exchange_also_checks_host_and_origin()
    {
        var (wrongHost, _, _) = await InvokeAsync("/auth", "?token=secret-token", host: "evil.example:51234");
        var (wrongOrigin, _, _) = await InvokeAsync("/auth", "?token=secret-token", origin: "http://evil.example");

        Assert.Equal(StatusCodes.Status400BadRequest, wrongHost.Response.StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, wrongOrigin.Response.StatusCode);
        Assert.Empty(wrongOrigin.Response.Headers.SetCookie.ToString());
    }

    [Fact]
    public void Endpoint_generates_distinct_random_secrets()
    {
        var a = new DashboardEndpoint();
        var b = new DashboardEndpoint();

        Assert.NotEqual(a.Token, b.Token);
        Assert.NotEqual(a.Token, a.CookieValue);
        Assert.True(a.Token.Length >= 32);
    }

    [Fact]
    public async Task Port_zero_in_settings_picks_a_free_port_and_saves_it()
    {
        var app = new TestApp(DateTimeOffset.UtcNow);
        var endpoint = new DashboardEndpoint();

        var port = await endpoint.ResolvePortAsync(app.Settings);

        Assert.InRange(port, 1, 65535);
        Assert.Equal(port, (await app.Settings.GetAsync()).DashboardPort);
        Assert.StartsWith("http://127.0.0.1:", endpoint.AuthUrl);
    }

    [Fact]
    public async Task Port_from_settings_is_used()
    {
        var app = new TestApp(DateTimeOffset.UtcNow);
        var saved = DashboardEndpoint.PickFreePort();
        await app.Settings.SaveAsync(new() { DashboardPort = saved });
        var endpoint = new DashboardEndpoint();

        Assert.Equal(saved, await endpoint.ResolvePortAsync(app.Settings));
        Assert.Null(endpoint.ReplacedSavedPort);
        Assert.Equal(saved, (await app.Settings.GetAsync()).DashboardPort);
    }

    [Fact]
    public async Task Saved_port_that_cannot_be_listened_on_is_replaced_and_the_new_one_is_saved()
    {
        // Another program holds the saved port; a port inside a range Windows reserved fails the same way.
        using var holder = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        holder.Start();
        var taken = ((System.Net.IPEndPoint)holder.LocalEndpoint).Port;
        var app = new TestApp(DateTimeOffset.UtcNow);
        await app.Settings.SaveAsync(new() { DashboardPort = taken });
        var endpoint = new DashboardEndpoint();

        var port = await endpoint.ResolvePortAsync(app.Settings);

        Assert.NotEqual(taken, port);
        Assert.True(DashboardEndpoint.CanListenOn(port));
        Assert.Equal(taken, endpoint.ReplacedSavedPort);
        Assert.Equal(port, (await app.Settings.GetAsync()).DashboardPort);
        Assert.Equal($"http://127.0.0.1:{port}", endpoint.BaseUrl);

        // The next start finds the new port in the settings and stays on it.
        var next = new DashboardEndpoint();
        Assert.Equal(port, await next.ResolvePortAsync(app.Settings));
        Assert.Null(next.ReplacedSavedPort);
    }

    [Fact]
    public void Free_port_comes_from_below_the_range_windows_reserves_blocks_in()
    {
        var port = DashboardEndpoint.PickFreePort();

        // Thirty-two random tries in a range of 25 000 ports do not all hit a taken one.
        Assert.InRange(port, DashboardEndpoint.PreferredFirstPort, DashboardEndpoint.PreferredLastPort);
        Assert.True(DashboardEndpoint.CanListenOn(port));
    }

    [Fact]
    public void Port_and_token_options_are_honoured_in_demo_mode_only()
    {
        var demo = AppOptions.Parse(["--demo", "--port", "5050", "--token", "demo"]);
        var real = AppOptions.Parse(["--port", "5050", "--token", "demo"]);

        Assert.True(demo.Demo);
        Assert.Equal(5050, demo.Port);
        Assert.Equal("demo", demo.Token);
        Assert.False(real.Demo);
        Assert.Null(real.Port);
        Assert.Null(real.Token);
    }
}

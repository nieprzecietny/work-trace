using System.Security.Cryptography;
using System.Text;
using WorkTrace.App.Mcp;

namespace WorkTrace.App.Hosting;

/// <summary>
/// First middleware of the pipeline. In order:
/// 1. the Host header must be the loopback host and the dashboard port (DNS rebinding);
/// 2. a present Origin header must be the dashboard's own origin (cross-site WebSocket / POST);
/// 3. <c>/auth?token=…</c> exchanges the per-process token for an HttpOnly, SameSite=Strict cookie and redirects
///    to the start page, or to the dashboard page named by <c>to</c> (<see cref="DashboardEndpoint.IsLocalPage"/>);
/// 4. the MCP endpoint (<see cref="McpAccess.Path"/>) is for an assistant, not a browser: it needs the MCP key
///    as a bearer token and the user's switch, and the cookie does not open it;
/// 5. every other request, including static files and the Blazor hub, needs that cookie.
/// </summary>
public sealed class DashboardSecurityMiddleware(RequestDelegate next, DashboardEndpoint endpoint, McpAccess? mcp = null)
{
    public const string AuthPath = "/auth";

    private static readonly string[] LoopbackHosts = ["127.0.0.1", "localhost"];

    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["X-Frame-Options"] = "DENY";
        response.Headers["Referrer-Policy"] = "no-referrer";

        if (!IsAllowedHost(request.Host))
        {
            await WritePlainAsync(context, StatusCodes.Status400BadRequest, "Nieprawidłowy nagłówek Host.");
            return;
        }

        if (request.Headers.Origin.Count > 0 && !IsOwnOrigin(request.Headers.Origin.ToString(), request.Host))
        {
            await WritePlainAsync(context, StatusCodes.Status403Forbidden, "Niedozwolone źródło żądania.");
            return;
        }

        if (request.Path.Equals(AuthPath, StringComparison.OrdinalIgnoreCase))
        {
            await HandleAuthAsync(context);
            return;
        }

        if (McpAccess.IsMcpPath(request.Path))
        {
            await HandleMcpAsync(context);
            return;
        }

        if (!HasValidCookie(request))
        {
            await WriteHintAsync(context);
            return;
        }

        await next(context);
    }

    /// <summary>
    /// The key first, so that a caller without it learns nothing, not even whether the endpoint is switched on.
    /// </summary>
    private async Task HandleMcpAsync(HttpContext context)
    {
        if (mcp is null || !mcp.IsValidToken(McpAccess.BearerOf(context.Request)))
        {
            context.Response.Headers.WWWAuthenticate = "Bearer";
            await WritePlainAsync(context, StatusCodes.Status401Unauthorized, "WorkTrace MCP: missing or wrong key.");
            return;
        }

        if (!(await mcp.GetPermissionsAsync(context.RequestAborted)).Enabled)
        {
            await WritePlainAsync(context, StatusCodes.Status403Forbidden,
                "WorkTrace MCP is switched off. Switch it on in the WorkTrace dashboard: Ustawienia → Asystent AI (MCP).");
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        await next(context);
    }

    private async Task HandleAuthAsync(HttpContext context)
    {
        var token = context.Request.Query["token"].ToString();
        if (!FixedTimeEquals(token, endpoint.Token))
        {
            await WriteHintAsync(context);
            return;
        }

        context.Response.Cookies.Append(DashboardEndpoint.CookieName, endpoint.CookieValue, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Secure = false,
            Path = "/",
            IsEssential = true,
        });
        context.Response.Headers.CacheControl = "no-store";
        var page = context.Request.Query[DashboardEndpoint.PageParameter].ToString();
        context.Response.Redirect(DashboardEndpoint.IsLocalPage(page) ? page : "/");
    }

    internal bool IsAllowedHost(HostString host)
    {
        if (!host.HasValue || host.Port != endpoint.Port)
        {
            return false;
        }

        foreach (var allowed in LoopbackHosts)
        {
            if (string.Equals(host.Host, allowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsOwnOrigin(string origin, HostString host) =>
        string.Equals(origin, "http://" + host.Value, StringComparison.OrdinalIgnoreCase);

    private bool HasValidCookie(HttpRequest request) =>
        request.Cookies.TryGetValue(DashboardEndpoint.CookieName, out var value)
        && value is not null
        && FixedTimeEquals(value, endpoint.CookieValue);

    private static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static Task WritePlainAsync(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/plain; charset=utf-8";
        return context.Response.WriteAsync(message);
    }

    internal const string HintMarker = "Otwórz panel z ikony WorkTrace";

    private static Task WriteHintAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        return context.Response.WriteAsync($$"""
            <!DOCTYPE html>
            <html lang="pl">
            <head><meta charset="utf-8" /><title>WorkTrace</title>
            <style>body{font-family:Segoe UI,sans-serif;max-width:32rem;margin:4rem auto;color:#222}h1{font-size:1.3rem}</style>
            </head>
            <body>
            <h1>WorkTrace – brak dostępu</h1>
            <p>{{HintMarker}} w obszarze powiadomień (menu <b>Otwórz panel</b>).</p>
            <p>Panel działa tylko lokalnie i wymaga jednorazowego klucza, który przekazuje ikona w zasobniku.</p>
            </body>
            </html>
            """);
    }
}

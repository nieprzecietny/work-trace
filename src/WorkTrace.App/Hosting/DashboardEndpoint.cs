using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using WorkTrace.Core.Abstractions;

namespace WorkTrace.App.Hosting;

/// <summary>
/// Where the dashboard listens and the per-process secrets that protect it.
/// The token is handed out by the tray ("Otwórz panel") and exchanged at <c>/auth</c> for the session cookie;
/// the cookie value is a separate random value so the token never sits in the browser's cookie jar.
/// </summary>
public sealed class DashboardEndpoint
{
    public const string CookieName = "worktrace_auth";

    public DashboardEndpoint(string? token = null, int port = 0)
    {
        Token = string.IsNullOrEmpty(token) ? RandomSecret() : token;
        CookieValue = RandomSecret();
        Port = port;
    }

    public string Token { get; }

    public string CookieValue { get; }

    /// <summary>0 until <see cref="ResolvePortAsync"/> ran (or a port was given).</summary>
    public int Port { get; private set; }

    public string BaseUrl => $"http://127.0.0.1:{Port}";

    /// <summary>The URL the tray opens: exchanges the token for the cookie and redirects to the dashboard.</summary>
    public string AuthUrl => $"{BaseUrl}/auth?token={Uri.EscapeDataString(Token)}";

    /// <summary>Path of the gaps page.</summary>
    public const string GapsPage = "/luki";

    /// <summary>Query parameter of <c>/auth</c> naming the page to land on.</summary>
    public const string PageParameter = "to";

    private static readonly System.Buffers.SearchValues<char> PageCharacters =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789-");

    /// <summary>
    /// Like <see cref="AuthUrl"/>, landing on one of the dashboard's own pages. Anything that is not a
    /// <see cref="IsLocalPage">local page</see> gives the plain URL.
    /// </summary>
    public string AuthUrlFor(string page) =>
        IsLocalPage(page) && page.Length > 1 ? $"{AuthUrl}&{PageParameter}={Uri.EscapeDataString(page)}" : AuthUrl;

    /// <summary>
    /// True for a path the token exchange may redirect to: a slash and one segment of lower-case letters, digits
    /// and hyphens ("/luki"). Nothing with a second slash, a backslash, a scheme, a dot or a query passes, so the
    /// redirect cannot leave the dashboard.
    /// </summary>
    public static bool IsLocalPage(string? path) =>
        path is { Length: > 0 and <= 64 } && path[0] == '/' && !path.AsSpan(1).ContainsAnyExcept(PageCharacters);

    /// <summary>
    /// Fixed port when one was given; otherwise the settings value, where 0 picks a free port and saves it.
    /// Without a settings store (not wired yet) a free port is used.
    /// </summary>
    public async Task<int> ResolvePortAsync(ISettingsStore? settingsStore, CancellationToken ct = default)
    {
        if (Port > 0)
        {
            return Port;
        }

        if (settingsStore is null)
        {
            Port = PickFreePort();
            return Port;
        }

        var settings = await settingsStore.GetAsync(ct);
        if (settings.DashboardPort is > 0 and <= 65535)
        {
            Port = settings.DashboardPort;
            return Port;
        }

        Port = PickFreePort();
        await settingsStore.SaveAsync(settings with { DashboardPort = Port }, ct);
        return Port;
    }

    public static int PickFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string RandomSecret() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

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

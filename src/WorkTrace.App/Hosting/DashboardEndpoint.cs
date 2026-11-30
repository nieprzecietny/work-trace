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

    /// <summary>Path of the settings page.</summary>
    public const string SettingsPage = "/ustawienia";

    /// <summary>
    /// The port the settings held when this run could not listen on it, with what was in the way; null otherwise.
    /// <see cref="Port"/> is then its replacement, already saved in its place, so whatever was set up against the
    /// old address (an assistant's MCP address) has to be pointed at the new one.
    /// </summary>
    public PortConflict? SavedPortConflict { get; private set; }

    /// <summary>The port of <see cref="SavedPortConflict"/>.</summary>
    public int? ReplacedSavedPort => SavedPortConflict?.Port;

    /// <summary>How long the port gets to be free after its holder was closed.</summary>
    internal TimeSpan PortReleaseWait { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Fixed port when one was given; otherwise the settings value, where 0 picks a free port and saves it.
    /// The port looks after itself: a saved one that cannot be listened on (taken by another program, or inside a
    /// range Windows reserved at boot) is replaced by a free one, which is saved, see
    /// <see cref="SavedPortConflict"/>. The tracker must start without anyone setting a port by hand, and the port
    /// stays the same from start to start for as long as it works.
    /// With <paramref name="conflicts"/> the reason is found out, and when it is a program that can be closed the
    /// user is asked first: closing it keeps the saved port. No answer means another port.
    /// Without a settings store (not wired yet) a free port is used.
    /// </summary>
    public async Task<int> ResolvePortAsync(ISettingsStore? settingsStore, IPortConflictHandler? conflicts = null, CancellationToken ct = default)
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
            var saved = settings.DashboardPort;
            var error = ProbeListen(saved);
            if (error == SocketError.Success)
            {
                Port = saved;
                return Port;
            }

            var conflict = conflicts?.Describe(saved, error) ?? PortConflict.FromError(saved, error);
            if (conflicts is not null && conflict.Holder is { CanClose: true } holder
                && await conflicts.AskAsync(conflict, ct) == PortChoice.CloseProgram
                && await conflicts.CloseAsync(holder, ct)
                && await BecomesFreeAsync(saved, ct))
            {
                Port = saved;
                return Port;
            }

            SavedPortConflict = conflict;
        }

        Port = PickFreePort();
        await settingsStore.SaveAsync(settings with { DashboardPort = Port }, ct);
        return Port;
    }

    /// <summary>A closed program's sockets are released a moment after it ends.</summary>
    private async Task<bool> BecomesFreeAsync(int port, CancellationToken ct)
    {
        var step = TimeSpan.FromMilliseconds(100);
        for (var waited = TimeSpan.Zero; ; waited += step)
        {
            if (CanListenOn(port))
            {
                return true;
            }

            if (waited >= PortReleaseWait)
            {
                return false;
            }

            await Task.Delay(step, ct);
        }
    }

    // Windows takes the port of a bind to port 0 from its dynamic range (49152 and up unless reconfigured). Hyper-V
    // and WinNAT reserve blocks of a hundred ports in that same range at every boot, different ones each time, and
    // a bind inside a block fails with WSAEACCES. A port that is saved and reused must therefore come from below
    // that range; the range here also stays clear of the low, well-known ports.
    internal const int PreferredFirstPort = 20000;
    internal const int PreferredLastPort = 44999;
    private const int PreferredAttempts = 32;

    /// <summary>
    /// A loopback port that can be listened on now: a random one from the preferred range, or, when none of the
    /// tries there is free, whatever the system hands out.
    /// </summary>
    public static int PickFreePort()
    {
        for (var attempt = 0; attempt < PreferredAttempts; attempt++)
        {
            var candidate = RandomNumberGenerator.GetInt32(PreferredFirstPort, PreferredLastPort + 1);
            if (CanListenOn(candidate))
            {
                return candidate;
            }
        }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>True when a loopback listener can be opened on the port right now.</summary>
    public static bool CanListenOn(int port) => ProbeListen(port) == SocketError.Success;

    /// <summary>
    /// Opens and closes a loopback listener on the port. The error tells the reasons apart: access denied for a
    /// port inside a range Windows reserved, address in use for one a program holds.
    /// </summary>
    internal static SocketError ProbeListen(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return SocketError.Success;
        }
        catch (SocketException ex)
        {
            return ex.SocketErrorCode;
        }
    }

    private static string RandomSecret() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

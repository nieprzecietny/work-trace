using System.Security.Cryptography;
using System.Text;
using WorkTrace.App.Hosting;
using WorkTrace.App.Runtime;
using WorkTrace.Core.Abstractions;

namespace WorkTrace.App.Mcp;

/// <summary>What an assistant may do through MCP right now, from the three switches in the settings.</summary>
/// <param name="Enabled">The endpoint answers at all: topics and hours.</param>
/// <param name="Details">Names of business signals and notes of manual entries may be returned.</param>
/// <param name="Actions">Tools may change data.</param>
public sealed record McpPermissions(bool Enabled, bool Details, bool Actions);

/// <summary>
/// The door to the MCP endpoint: its address, the key a client presents and the user's switches.
/// The key is separate from the dashboard's per-process token and is kept in the database, so the assistant's
/// configuration survives restarts; the user can replace it at any time.
/// </summary>
public sealed class McpAccess(DatabaseMaintenance database, ISettingsStore settings, DashboardEndpoint endpoint)
{
    /// <summary>Path of the endpoint on the dashboard's loopback address.</summary>
    public const string Path = "/mcp";

    internal const string TokenKey = "mcp_token";

    private readonly Lock _sync = new();
    private string? _token;

    public string Url => endpoint.BaseUrl + Path;

    /// <summary>The key, created on first use.</summary>
    public string Token
    {
        get
        {
            lock (_sync)
            {
                if (_token is null)
                {
                    _token = database.ReadSetting(TokenKey);
                    if (string.IsNullOrEmpty(_token))
                    {
                        _token = NewToken();
                        database.WriteSetting(TokenKey, _token);
                    }
                }

                return _token;
            }
        }
    }

    /// <summary>Replaces the key; a client configured with the old one is locked out.</summary>
    public string RegenerateToken()
    {
        lock (_sync)
        {
            _token = NewToken();
            database.WriteSetting(TokenKey, _token);
            return _token;
        }
    }

    public bool IsValidToken(string? presented) =>
        !string.IsNullOrEmpty(presented)
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(Token));

    public async Task<McpPermissions> GetPermissionsAsync(CancellationToken ct = default)
    {
        var current = await settings.GetAsync(ct);
        return new McpPermissions(current.McpEnabled, current.McpEnabled && current.McpDetails, current.McpEnabled && current.McpActions);
    }

    public static bool IsMcpPath(PathString path) => path.StartsWithSegments(Path, StringComparison.OrdinalIgnoreCase);

    /// <summary>The key from an <c>Authorization: Bearer …</c> header, or null.</summary>
    public static string? BearerOf(HttpRequest request)
    {
        const string scheme = "Bearer ";
        var header = request.Headers.Authorization.ToString();
        return header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) ? header[scheme.Length..].Trim() : null;
    }

    private static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

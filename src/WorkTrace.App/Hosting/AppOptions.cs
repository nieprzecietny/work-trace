using System.Globalization;

namespace WorkTrace.App.Hosting;

/// <summary>
/// Command-line options. <c>--port</c> and <c>--token</c> are honoured in demo mode only, <c>--data-dir</c> in real
/// mode only.
/// </summary>
public sealed record AppOptions
{
    public bool Demo { get; init; }

    /// <summary>Fixed dashboard port (demo only); null uses the settings.</summary>
    public int? Port { get; init; }

    /// <summary>Fixed dashboard token (demo only); null generates a random per-process token.</summary>
    public string? Token { get; init; }

    /// <summary>Data directory (real mode only); null uses <c>%LOCALAPPDATA%\WorkTrace</c>.</summary>
    public string? DataDirectory { get; init; }

    public static AppOptions Parse(IReadOnlyList<string> args)
    {
        var demo = false;
        int? port = null;
        string? token = null;
        string? dataDirectory = null;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--demo":
                    demo = true;
                    break;
                case "--port" when i + 1 < args.Count:
                    if (int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p is > 0 and <= 65535)
                    {
                        port = p;
                    }

                    break;
                case "--token" when i + 1 < args.Count:
                    var t = args[++i];
                    if (t.Length > 0)
                    {
                        token = t;
                    }

                    break;
                case "--data-dir" when i + 1 < args.Count:
                    var d = args[++i];
                    if (!string.IsNullOrWhiteSpace(d))
                    {
                        dataDirectory = d;
                    }

                    break;
            }
        }

        return demo
            ? new AppOptions { Demo = true, Port = port, Token = token }
            : new AppOptions { DataDirectory = dataDirectory };
    }
}

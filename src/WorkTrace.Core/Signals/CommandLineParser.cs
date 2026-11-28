using System.Globalization;
using System.Text;

namespace WorkTrace.Core.Signals;

/// <summary>What a remote-session command line points at. Every member is optional.</summary>
/// <param name="User">Login name (<c>user@host</c>, <c>-l user</c>).</param>
/// <param name="Host">Target host name or IP literal, as written (not resolved).</param>
/// <param name="Port">Explicit port, when given.</param>
/// <param name="Session">Saved session name (PuTTY <c>-load</c> / <c>@session</c>).</param>
/// <param name="RdpFile">An <c>.rdp</c> file argument of mstsc (full argument as written).</param>
public sealed record RemoteTarget(
    string? User = null,
    string? Host = null,
    int? Port = null,
    string? Session = null,
    string? RdpFile = null)
{
    public static RemoteTarget None { get; } = new();

    public bool IsEmpty => User is null && Host is null && Port is null && Session is null && RdpFile is null;
}

/// <summary>
/// Pure parsers for the command lines of remote-session clients. Input is a full process command line
/// (already redacted by <c>SecretRedactor</c>), with the program as the first argument; the program argument is
/// skipped when it names an executable. Parsers never throw; unknown input yields <see cref="RemoteTarget.None"/>.
/// </summary>
public static class CommandLineParser
{
    private static readonly HashSet<string> MstscNames = new(StringComparer.OrdinalIgnoreCase) { "mstsc" };

    private static readonly HashSet<string> PuttyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "putty", "puttytel", "putty_portable", "kitty", "kitty_portable", "plink", "klink",
    };

    private static readonly HashSet<string> SshNames = new(StringComparer.OrdinalIgnoreCase) { "ssh" };

    // PuTTY / plink / KiTTY options that consume the next argument (case-sensitive: -l user vs -L forward).
    private static readonly HashSet<string> PuttyValueOptions = new(StringComparer.Ordinal)
    {
        "-load", "-l", "-P", "-pw", "-pwfile", "-i", "-L", "-R", "-D", "-m", "-sercfg", "-hostkey", "-loghost",
        "-proxycmd", "-sessionlog", "-sshlog", "-sshrawlog", "-J", "-jumphost", "-cert",
        // KiTTY extensions.
        "-pass", "-title", "-classname", "-cmd", "-folder", "-kload", "-loginscript", "-xpos", "-ypos",
        "-width", "-height", "-log",
    };

    // OpenSSH options that take a value (either glued "-p2222" or as the next argument).
    private const string SshValueOptionChars = "BbcDEeFIiJLlmOopQRSWw";

    /// <summary>True when the program part of a command line names one of the PuTTY-family clients.</summary>
    public static bool IsPuttyFamily(string? process) => process is not null && PuttyNames.Contains(process);

    /// <summary>Splits a Windows command line the way <c>CommandLineToArgvW</c> does (quotes, backslash escapes).</summary>
    public static IReadOnlyList<string> SplitArguments(string? commandLine)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return result;
        }

        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;
        var text = commandLine;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\\')
            {
                var start = i;
                while (i < text.Length && text[i] == '\\')
                {
                    i++;
                }

                var count = i - start;
                if (i < text.Length && text[i] == '"')
                {
                    current.Append('\\', count / 2);
                    if (count % 2 == 1)
                    {
                        current.Append('"');
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }
                }
                else
                {
                    current.Append('\\', count);
                    i--;
                }

                hasToken = true;
                continue;
            }

            if (ch == '"')
            {
                if (inQuotes && i + 1 < text.Length && text[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }

                hasToken = true;
                continue;
            }

            if (!inQuotes && char.IsWhiteSpace(ch))
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }

                continue;
            }

            current.Append(ch);
            hasToken = true;
        }

        if (hasToken)
        {
            result.Add(current.ToString());
        }

        return result;
    }

    /// <summary>The lower-case program stem ("putty", "mstsc") of the first argument, or "".</summary>
    public static string ProgramOf(string? commandLine)
    {
        var args = SplitArguments(commandLine);
        return args.Count == 0 ? "" : ProgramStem(args[0]);
    }

    /// <summary>mstsc: <c>/v:host[:port]</c> (also <c>[ipv6]:port</c>) and an <c>.rdp</c> file argument.</summary>
    public static RemoteTarget ParseMstsc(string? commandLine)
    {
        var args = Arguments(commandLine, MstscNames);
        string? host = null;
        int? port = null;
        string? rdpFile = null;

        foreach (var arg in args)
        {
            if (arg.Length > 3 && (arg[0] == '/' || arg[0] == '-') && (arg[1] == 'v' || arg[1] == 'V') && arg[2] == ':')
            {
                if (host is null && TrySplitHostPort(arg[3..], out var h, out var p))
                {
                    host = h;
                    port = p;
                }

                continue;
            }

            if (arg.Length > 4 && arg[0] != '/' && arg[0] != '-' && arg.EndsWith(".rdp", StringComparison.OrdinalIgnoreCase))
            {
                rdpFile ??= arg;
            }
        }

        return new RemoteTarget(Host: host, Port: port, RdpFile: rdpFile);
    }

    /// <summary>
    /// PuTTY, KiTTY, plink: <c>-load "Session"</c>, <c>@Session</c>, <c>[user@]host</c>, <c>-l user</c>, <c>-P port</c>.
    /// Options that take a value are skipped together with it; arguments after the host (plink's remote command) are ignored.
    /// </summary>
    public static RemoteTarget ParsePuttyFamily(string? commandLine)
    {
        var args = Arguments(commandLine, PuttyNames);
        string? user = null;
        string? host = null;
        int? port = null;
        string? session = null;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg.Length > 1 && arg[0] == '-')
            {
                if (!PuttyValueOptions.Contains(arg))
                {
                    continue; // a flag such as -ssh, -batch, -v, -A
                }

                var value = i + 1 < args.Count ? args[++i] : null;
                switch (arg)
                {
                    case "-load":
                        session ??= Clean(value);
                        break;
                    case "-l":
                        user ??= Clean(value);
                        break;
                    case "-P":
                        port ??= ParsePort(value);
                        break;
                }

                continue;
            }

            if (host is not null)
            {
                break; // plink: the rest is the remote command
            }

            if (arg.Length > 1 && arg[0] == '@')
            {
                session ??= Clean(arg[1..]);
                continue;
            }

            var (u, h) = SplitUserHost(arg);
            if (h is null)
            {
                continue;
            }

            if (TrySplitHostPort(h, out var hostOnly, out var p))
            {
                host = hostOnly;
                port ??= p;
            }

            user ??= u;
        }

        return new RemoteTarget(user, host, port, session);
    }

    /// <summary>
    /// OpenSSH <c>ssh.exe</c>: <c>[user@]host</c> or <c>ssh://[user@]host[:port]</c>, <c>-l user</c>, <c>-p port</c>,
    /// <c>-o User=</c> / <c>-o Port=</c>. Options that take a value (<c>-i key</c>, <c>-J jump</c>, <c>-L spec</c>, ...)
    /// are skipped together with it, glued or not; the remote command after the destination is ignored.
    /// </summary>
    public static RemoteTarget ParseSsh(string? commandLine)
    {
        var args = Arguments(commandLine, SshNames);
        string? user = null;
        string? host = null;
        int? port = null;
        var optionsEnded = false;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (!optionsEnded && arg == "--")
            {
                optionsEnded = true;
                continue;
            }

            if (!optionsEnded && arg.Length > 1 && arg[0] == '-')
            {
                for (var c = 1; c < arg.Length; c++)
                {
                    var option = arg[c];
                    if (!SshValueOptionChars.Contains(option))
                    {
                        continue; // a flag; flags may be combined ("-vA")
                    }

                    string? value = c + 1 < arg.Length ? arg[(c + 1)..] : (i + 1 < args.Count ? args[++i] : null);
                    switch (option)
                    {
                        case 'l':
                            user ??= Clean(value);
                            break;
                        case 'p':
                            port ??= ParsePort(value);
                            break;
                        case 'o':
                            ApplySshOption(value, ref user, ref port);
                            break;
                    }

                    break; // the value consumed the rest of this argument
                }

                continue;
            }

            if (host is not null)
            {
                break; // the remote command
            }

            var destination = arg;
            if (destination.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
            {
                destination = destination[6..].TrimEnd('/');
            }

            var (u, h) = SplitUserHost(destination);
            if (h is null)
            {
                continue;
            }

            if (TrySplitHostPort(h, out var hostOnly, out var p))
            {
                host = hostOnly;
                port ??= p;
            }

            user ??= u;
        }

        return new RemoteTarget(user, host, port);
    }

    /// <summary>
    /// Splits <c>host</c>, <c>host:port</c>, <c>[v6]</c>, <c>[v6]:port</c>. A bare IPv6 literal stays whole.
    /// False when nothing that looks like a host remains.
    /// </summary>
    public static bool TrySplitHostPort(string? value, out string host, out int? port)
    {
        host = "";
        port = null;
        var text = Clean(value);
        if (text is null)
        {
            return false;
        }

        if (text[0] == '[')
        {
            var close = text.IndexOf(']');
            if (close <= 1)
            {
                return false;
            }

            host = text[1..close];
            if (close + 1 < text.Length && text[close + 1] == ':')
            {
                port = ParsePort(text[(close + 2)..]);
            }

            return IsHostLike(host);
        }

        var colon = text.IndexOf(':');
        if (colon > 0 && colon == text.LastIndexOf(':'))
        {
            var portText = text[(colon + 1)..];
            var p = ParsePort(portText);
            if (p is null && (portText.Length == 0 || portText.All(char.IsAsciiDigit)))
            {
                return false; // "host:" or "host:99999"
            }

            if (p is not null)
            {
                port = p;
                text = text[..colon];
            }
        }

        host = text.TrimEnd('.');
        return IsHostLike(host);
    }

    /// <summary>A plausible host name or IP literal: letters, digits, '.', '-', '_' and ':' (IPv6), no spaces.</summary>
    public static bool IsHostLike(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 253)
        {
            return false;
        }

        var hasAlnum = false;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                hasAlnum = true;
                continue;
            }

            if (ch is not ('.' or '-' or '_' or ':' or '%'))
            {
                return false;
            }
        }

        return hasAlnum && text[0] != '-' && text[0] != '.';
    }

    private static void ApplySshOption(string? value, ref string? user, ref int? port)
    {
        var text = Clean(value);
        if (text is null)
        {
            return;
        }

        var separator = text.IndexOfAny(['=', ' ']);
        if (separator <= 0)
        {
            return;
        }

        var name = text[..separator].Trim();
        var optionValue = text[(separator + 1)..].Trim();
        if (name.Equals("User", StringComparison.OrdinalIgnoreCase))
        {
            user ??= Clean(optionValue);
        }
        else if (name.Equals("Port", StringComparison.OrdinalIgnoreCase))
        {
            port ??= ParsePort(optionValue);
        }
    }

    private static (string? User, string? Host) SplitUserHost(string arg)
    {
        var text = Clean(arg);
        if (text is null)
        {
            return (null, null);
        }

        var at = text.LastIndexOf('@');
        string? user = null;
        if (at >= 0)
        {
            user = Clean(text[..at]);
            text = text[(at + 1)..];
        }

        if (text.Length == 0 || text.Contains('\\') || text.Contains('/'))
        {
            return (null, null);
        }

        return (user, text);
    }

    private static List<string> Arguments(string? commandLine, HashSet<string> programNames)
    {
        var args = SplitArguments(commandLine).ToList();
        if (args.Count > 0 && LooksLikeProgram(args[0], programNames))
        {
            args.RemoveAt(0);
        }

        return args;
    }

    private static bool LooksLikeProgram(string arg, HashSet<string> programNames)
    {
        if (arg.Length == 0 || arg[0] == '-' || arg[0] == '/' && !arg.Contains('\\'))
        {
            return false;
        }

        return arg.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || programNames.Contains(ProgramStem(arg));
    }

    private static string ProgramStem(string arg)
    {
        var name = arg;
        var slash = name.LastIndexOfAny(['\\', '/']);
        if (slash >= 0)
        {
            name = name[(slash + 1)..];
        }

        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return name.ToLowerInvariant();
    }

    private static int? ParsePort(string? value)
    {
        var text = Clean(value);
        return text is not null
            && text.Length <= 5
            && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            && port is > 0 and <= 65535
            ? port
            : null;
    }

    private static string? Clean(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.Trim().Trim('"', '\'').Trim();
        return text.Length == 0 ? null : text;
    }
}

using System.Text;
using Microsoft.Win32;
using WorkTrace.Capture.Windows.SystemNative;

namespace WorkTrace.Capture.Windows.Processes;

/// <summary>Host and user stored in a PuTTY (or KiTTY) saved session.</summary>
internal readonly record struct PuttySession(string? Host, string? User);

/// <summary>PuTTY's registry key-name escaping (windows/storage.c: mungestr / unmungestr).</summary>
internal static class PuttySessionName
{
    /// <summary>
    /// Escapes space, backslash, '*', '?', '%', control and non-ASCII bytes, and a leading '.', as %XX.
    /// The name is converted to bytes with <paramref name="encoding"/> (PuTTY uses the ANSI code page).
    /// </summary>
    internal static string Encode(string name, Encoding encoding)
    {
        var builder = new StringBuilder(name.Length + 8);
        var first = true;
        foreach (var b in encoding.GetBytes(name))
        {
            if (b == ' ' || b == '\\' || b == '*' || b == '?' || b == '%' || b < ' ' || b > '~' || (b == '.' && first))
            {
                builder.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            }
            else
            {
                builder.Append((char)b);
            }

            first = false;
        }

        return builder.ToString();
    }

    /// <summary>Reverses <see cref="Encode"/>. Malformed escapes are kept literally.</summary>
    internal static string Decode(string keyName, Encoding encoding)
    {
        var bytes = new List<byte>(keyName.Length);
        for (var i = 0; i < keyName.Length; i++)
        {
            if (keyName[i] == '%' && i + 2 < keyName.Length && IsHex(keyName[i + 1]) && IsHex(keyName[i + 2]))
            {
                bytes.Add(Convert.ToByte(keyName.Substring(i + 1, 2), 16));
                i += 2;
            }
            else
            {
                foreach (var b in encoding.GetBytes(keyName[i].ToString()))
                {
                    bytes.Add(b);
                }
            }
        }

        return encoding.GetString(bytes.ToArray());
    }

    /// <summary>
    /// HostName may carry "user@host"; an explicit UserName wins. Empty values become null.
    /// </summary>
    internal static PuttySession FromValues(string? hostName, string? userName)
    {
        var host = string.IsNullOrWhiteSpace(hostName) ? null : hostName.Trim();
        var user = string.IsNullOrWhiteSpace(userName) ? null : userName.Trim();
        if (host is not null)
        {
            var at = host.LastIndexOf('@');
            if (at >= 0)
            {
                user ??= at > 0 ? host[..at] : null;
                host = at + 1 < host.Length ? host[(at + 1)..] : null;
            }
        }

        return new PuttySession(host, user);
    }

    private static bool IsHex(char c) => char.IsAsciiHexDigit(c);
}

/// <summary>Read-only lookup of saved sessions in HKCU (PuTTY, and KiTTY's registry mode).</summary>
internal sealed class PuttySessionStore
{
    private const string PuttyRoot = @"Software\SimonTatham\PuTTY\Sessions";
    private const string KittyRoot = @"Software\9bis.com\KiTTY\Sessions";
    private const int MaxScannedSessions = 1000;

    private readonly Encoding[] _encodings;

    internal PuttySessionStore()
    {
        var ansi = AnsiEncoding();
        _encodings = ansi.CodePage == Encoding.UTF8.CodePage ? [Encoding.UTF8] : [ansi, Encoding.UTF8];
    }

    internal PuttySession? Find(string sessionName, bool includeKitty)
    {
        var roots = includeKitty ? new[] { KittyRoot, PuttyRoot } : [PuttyRoot];
        foreach (var root in roots)
        {
            if (TryFind(root, sessionName) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private PuttySession? TryFind(string rootPath, string sessionName)
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(rootPath, writable: false);
            if (root is null)
            {
                return null;
            }

            foreach (var encoding in _encodings)
            {
                using var direct = root.OpenSubKey(PuttySessionName.Encode(sessionName, encoding), writable: false);
                if (direct is not null)
                {
                    return Read(direct);
                }
            }

            // Fall back to decoding every stored name (covers code-page differences).
            foreach (var keyName in root.GetSubKeyNames().Take(MaxScannedSessions))
            {
                if (_encodings.Any(encoding => PuttySessionName.Decode(keyName, encoding).Equals(sessionName, StringComparison.OrdinalIgnoreCase)))
                {
                    using var key = root.OpenSubKey(keyName, writable: false);
                    return key is null ? null : Read(key);
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            // Unreadable registry: return what is known (nothing).
        }

        return null;
    }

    private static PuttySession Read(RegistryKey key) =>
        PuttySessionName.FromValues(key.GetValue("HostName") as string, key.GetValue("UserName") as string);

    private static Encoding AnsiEncoding()
    {
        try
        {
            var codePage = (int)SysKernel32.GetACP();
            if (codePage == Encoding.UTF8.CodePage)
            {
                return Encoding.UTF8;
            }

            return CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.Latin1;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or EntryPointNotFoundException)
        {
            return Encoding.Latin1;
        }
    }
}

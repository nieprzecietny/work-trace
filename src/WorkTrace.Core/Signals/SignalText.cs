using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace WorkTrace.Core.Signals;

/// <summary>Pure helpers that reduce URLs and paths to the stable keys rules and the learner work with.</summary>
public static class SignalText
{
    /// <summary>
    /// Lower-case host of an http(s) URL without a leading "www." and without port, path, query or credentials.
    /// A bare "host/path" without a scheme is treated as http. Other schemes (file, about, chrome, edge) yield null.
    /// </summary>
    public static string? DomainOf(string? url) => TryParseWebUrl(url, out var uri) ? DomainOf(uri) : null;

    /// <summary>A web address is cut so that it, " | " and a full title still fit a signal key.</summary>
    public const int MaxWebAddressLength = 300;

    /// <summary>A path segment longer than this is not a name.</summary>
    public const int MaxPathNameLength = 80;

    /// <summary>Stands in a web address for a path segment that is a value rather than a name.</summary>
    public const string PathValuePlaceholder = "{id}";

    /// <summary>
    /// Where on a site an http(s) page is: the <see cref="DomainOf(string?)">domain</see> followed by the path,
    /// every segment closed by '/' ("code.acme.example/acme/billing/pulls/"), so a prefix that ends with '/' matches
    /// whole segments only. Segments are percent-decoded and keep their case. The query, the fragment, credentials
    /// and the port are dropped. A segment that is not a name (<see cref="IsPathName"/>) is replaced by
    /// <see cref="PathValuePlaceholder"/>, so identifiers, tokens and coordinates never reach storage and the
    /// pages they tell apart share one address: "docs.acme.example/document/d/{id}/edit/". The address ends
    /// before it would exceed <see cref="MaxWebAddressLength"/>. Null without a domain or without a path: the
    /// domain alone says where a start page is.
    /// </summary>
    public static string? WebAddressOf(string? url)
    {
        if (!TryParseWebUrl(url, out var uri) || DomainOf(uri) is not { } domain)
        {
            return null;
        }

        var address = new StringBuilder(domain).Append('/');
        var start = address.Length;
        foreach (var escaped in uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var decoded = Uri.UnescapeDataString(escaped);
            var segment = IsPathName(decoded) ? decoded : PathValuePlaceholder;
            if (address.Length + segment.Length + 1 > MaxWebAddressLength)
            {
                break;
            }

            address.Append(segment).Append('/');
        }

        return address.Length == start ? null : address.ToString();
    }

    /// <summary>
    /// True for a path segment that reads as a name ("billing", "ACME-123", "Shared Documents", "v2.3", "42"):
    /// 1 to <see cref="MaxPathNameLength"/> letters, digits and <c>- _ . ~ @ + ( ) ' :</c> or inner spaces, with
    /// at least one letter or digit, and nothing in it that looks like a generated value. False for
    /// <list type="bullet">
    /// <item>anything with other characters: coordinates ("@52.23,21.01,17z"), parameter lists ("a;b=c"),
    /// padded base64, text the redactor masked;</item>
    /// <item>a GUID, with or without dashes;</item>
    /// <item>a run of letters and digits that is 32 or more characters long, is 9 or more digits, is 12 or more
    /// hexadecimal digits of both kinds, or is 16 or more characters with lower case, upper case and digits
    /// together or with three separate groups of digits (hashes, base64 and similar tokens, long numbers).</item>
    /// </list>
    /// The test errs towards "not a name": a real name taken for a value only loses its place in the address.
    /// </summary>
    public static bool IsPathName(string? segment)
    {
        if (string.IsNullOrEmpty(segment) || segment.Length > MaxPathNameLength
            || char.IsWhiteSpace(segment[0]) || char.IsWhiteSpace(segment[^1]))
        {
            return false;
        }

        var named = false;
        var runStart = -1;
        for (var i = 0; i <= segment.Length; i++)
        {
            var inRun = i < segment.Length && char.IsLetterOrDigit(segment[i]);
            if (inRun)
            {
                named = true;
                if (runStart < 0)
                {
                    runStart = i;
                }

                continue;
            }

            if (runStart >= 0)
            {
                if (IsGeneratedRun(segment.AsSpan(runStart, i - runStart)))
                {
                    return false;
                }

                runStart = -1;
            }

            if (i < segment.Length && segment[i] != ' ' && !"-_.~@+()':".Contains(segment[i]))
            {
                return false;
            }
        }

        return named && !IsGuid(segment);
    }

    /// <summary>"8-4-4-4-12" hexadecimal digits; the form without dashes is one run of 32 and fails as such.</summary>
    private static bool IsGuid(string segment)
    {
        if (segment.Length != 36)
        {
            return false;
        }

        for (var i = 0; i < segment.Length; i++)
        {
            var dash = i is 8 or 13 or 18 or 23;
            if (dash ? segment[i] != '-' : !char.IsAsciiHexDigit(segment[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A run of letters and digits that a program made up rather than a person (see <see cref="IsPathName"/>).</summary>
    private static bool IsGeneratedRun(ReadOnlySpan<char> run)
    {
        if (run.Length >= 32)
        {
            return true;
        }

        bool lower = false, upper = false, digit = false, hex = true, previousDigit = false;
        var digitGroups = 0;
        foreach (var ch in run)
        {
            var isDigit = char.IsDigit(ch);
            if (isDigit && !previousDigit)
            {
                digitGroups++;
            }

            previousDigit = isDigit;
            digit |= isDigit;
            lower |= char.IsLower(ch);
            upper |= char.IsUpper(ch);
            hex &= char.IsAsciiHexDigit(ch);
        }

        var letter = lower || upper;
        if (!letter)
        {
            return run.Length >= 9;
        }

        if (hex && digit && run.Length >= 12)
        {
            return true;
        }

        return run.Length >= 16 && ((lower && upper && digit) || digitGroups >= 3);
    }

    /// <summary>Parses an http(s) URL; a bare "host/path" without a scheme is treated as http.</summary>
    private static bool TryParseWebUrl(string? url, [NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var text = url.Trim();
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            if (HasOpaqueScheme(text))
            {
                return false; // about:blank, mailto:x, javascript:...
            }

            text = "http://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    private static string? DomainOf(Uri uri)
    {
        string host;
        try
        {
            host = uri.IdnHost;
        }
        catch (UriFormatException)
        {
            host = uri.Host;
        }

        return NormalizeDomain(host);
    }

    /// <summary>Lower-case, without trailing dot, without "www."; null when not host-like.</summary>
    public static string? NormalizeDomain(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return null;
        }

        var text = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (text.StartsWith("www.", StringComparison.Ordinal) && text.Length > 4)
        {
            text = text[4..];
        }

        text = text.Trim('[', ']');
        return CommandLineParser.IsHostLike(text) ? text : null;
    }

    /// <summary>True for a dotted-quad IPv4 literal.</summary>
    public static bool IsIPv4(string? text) =>
        TryParseIPv4(text, out _);

    /// <summary>Strict dotted-quad IPv4 parse ("10.0.0.1"); rejects the short forms <see cref="IPAddress.TryParse(string?, out IPAddress?)"/> accepts.</summary>
    public static bool TryParseIPv4(string? text, out uint address)
    {
        address = 0;
        if (string.IsNullOrEmpty(text) || text.Length > 15)
        {
            return false;
        }

        var parts = text.Split('.');
        if (parts.Length != 4)
        {
            return false;
        }

        foreach (var part in parts)
        {
            if (part.Length is 0 or > 3 || !part.All(char.IsAsciiDigit)
                || !uint.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var octet) || octet > 255)
            {
                return false;
            }

            address = (address << 8) | octet;
        }

        return true;
    }

    /// <summary>True for an IPv4 or IPv6 literal.</summary>
    public static bool IsIpLiteral(string? text) =>
        IsIPv4(text) || (text is not null && text.Contains(':') && IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6);

    /// <summary>
    /// A local ("C:\x") or UNC ("\\server\share\x") file-system path, normalized: forward slashes become
    /// backslashes, "\\?\" prefixes and "file:" URLs are unwrapped, duplicate and trailing separators removed
    /// ("C:" becomes "C:\"). Null for shell locations ("::{GUID}", "shell:", "This PC", "search-ms:").
    /// </summary>
    public static string? NormalizeFileSystemPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim().Trim('"').Trim();
        if (text.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var fileUri) || !fileUri.IsFile)
            {
                return null;
            }

            text = fileUri.LocalPath;
        }

        text = text.Replace('/', '\\');
        if (text.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            text = @"\\" + text[8..];
        }
        else if (text.StartsWith(@"\\?\", StringComparison.Ordinal) || text.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            text = text[4..];
        }

        var isUnc = text.StartsWith(@"\\", StringComparison.Ordinal);
        var isDrive = text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':' && (text.Length == 2 || text[2] == '\\');
        if (!isUnc && !isDrive)
        {
            return null;
        }

        var body = isUnc ? text[2..] : text;
        while (body.Contains(@"\\", StringComparison.Ordinal))
        {
            body = body.Replace(@"\\", @"\", StringComparison.Ordinal);
        }

        if (isUnc)
        {
            body = body.Trim('\\');
            if (body.Length == 0 || body[0] is '?' or '.' || body.Contains(':'))
            {
                return null;
            }

            return @"\\" + body;
        }

        body = char.ToUpperInvariant(body[0]) + body[1..];
        if (body.Length == 2)
        {
            return body + @"\";
        }

        body = body.TrimEnd('\\');
        return body.Length == 2 ? body + @"\" : body;
    }

    /// <summary>"\\server\share" of a UNC path (null for local paths and bare "\\server").</summary>
    public static string? UncShareOf(string? normalizedPath)
    {
        if (normalizedPath is null || !normalizedPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return null;
        }

        var parts = normalizedPath[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $@"\\{parts[0]}\{parts[1]}" : null;
    }

    /// <summary>Server name of a UNC path ("\\server[\share...]"), or null.</summary>
    public static string? UncHostOf(string? normalizedPath)
    {
        if (normalizedPath is null || !normalizedPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return null;
        }

        var parts = normalizedPath[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 1 && CommandLineParser.IsHostLike(parts[0]) ? parts[0] : null;
    }

    /// <summary>Last path segment (works for both '\' and '/').</summary>
    public static string? FileNameOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.TrimEnd('\\', '/');
        var slash = trimmed.LastIndexOfAny(['\\', '/']);
        var name = (slash >= 0 ? trimmed[(slash + 1)..] : trimmed).Trim();
        return name.Length == 0 || (name.Length == 2 && name[1] == ':') ? null : name;
    }

    /// <summary>Lower-case extension without the dot (1-10 letters/digits), or null.</summary>
    public static string? ExtensionOf(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return null;
        }

        var dot = fileName.LastIndexOf('.');
        if (dot <= 0 || dot == fileName.Length - 1)
        {
            return null;
        }

        var ext = fileName[(dot + 1)..];
        return ext.Length <= 10 && ext.All(char.IsAsciiLetterOrDigit) && ext.Any(char.IsAsciiLetter)
            ? ext.ToLowerInvariant()
            : null;
    }

    private static bool HasOpaqueScheme(string text)
    {
        // "acme.example:8080/x" and "localhost:3000" are host:port; "about:blank" and "mailto:x" are schemes.
        var colon = text.IndexOf(':');
        if (colon <= 0)
        {
            return false;
        }

        var scheme = text[..colon];
        var rest = text[(colon + 1)..];
        return !scheme.Contains('.') && !(rest.Length > 0 && char.IsAsciiDigit(rest[0]));
    }
}

using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace WorkTrace.Core.Signals;

/// <summary>Pure helpers that reduce URLs and paths to the stable keys rules and the learner work with.</summary>
public static class SignalText
{
    /// <summary>
    /// Lower-case host of an http(s) URL without a leading "www." and without port, path, query or credentials.
    /// A bare "host/path" without a scheme is treated as http. Other schemes (file, about, chrome, edge) yield null.
    /// </summary>
    public static string? DomainOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var text = url.Trim();
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            if (HasOpaqueScheme(text))
            {
                return null; // about:blank, mailto:x, javascript:...
            }

            text = "http://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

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

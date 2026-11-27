namespace WorkTrace.Capture.Windows.TopLevel;

/// <summary>Target host and user read from a Remote Desktop connection file.</summary>
internal readonly record struct RdpFileInfo(string? Host, string? User);

/// <summary>Minimal .rdp reader: only "full address", "alternate full address" and "username". Never reads secrets.</summary>
internal static class RdpFile
{
    private const long MaxFileBytes = 256 * 1024;

    internal static RdpFileInfo Parse(IEnumerable<string> lines)
    {
        string? full = null;
        string? alternate = null;
        string? user = null;
        foreach (var raw in lines)
        {
            if (!TrySplit(raw, out var name, out var value) || value.Length == 0)
            {
                continue;
            }

            if (name.Equals("full address", StringComparison.OrdinalIgnoreCase))
            {
                full ??= value;
            }
            else if (name.Equals("alternate full address", StringComparison.OrdinalIgnoreCase))
            {
                alternate ??= value;
            }
            else if (name.Equals("username", StringComparison.OrdinalIgnoreCase))
            {
                user ??= value;
            }
        }

        return new RdpFileInfo(HostOf(full) ?? HostOf(alternate), user);
    }

    /// <summary>Host part of "host", "host:port", "[v6]" or "[v6]:port". Null for empty input.</summary>
    internal static string? HostOf(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        var text = address.Trim();
        if (text.StartsWith('['))
        {
            var end = text.IndexOf(']', StringComparison.Ordinal);
            return end > 1 ? text[1..end] : null;
        }

        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0 && colon == text.LastIndexOf(':'))
        {
            text = text[..colon];
        }

        return text.Length > 0 ? text : null;
    }

    /// <summary>Reads a local .rdp file (UTF-16 or UTF-8). Null when missing, too large or unreadable.</summary>
    internal static RdpFileInfo? TryRead(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || !path.EndsWith(".rdp", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var file = new FileInfo(path);
            if (!file.Exists || file.Length > MaxFileBytes)
            {
                return null;
            }

            using var reader = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                lines.Add(line);
            }

            return Parse(lines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    // "name:type:value" where value may itself contain ':'.
    private static bool TrySplit(string line, out string name, out string value)
    {
        name = "";
        value = "";
        var first = line.IndexOf(':', StringComparison.Ordinal);
        if (first <= 0)
        {
            return false;
        }

        var second = line.IndexOf(':', first + 1);
        if (second < 0)
        {
            return false;
        }

        name = line[..first].Trim();
        value = line[(second + 1)..].Trim();
        return true;
    }
}

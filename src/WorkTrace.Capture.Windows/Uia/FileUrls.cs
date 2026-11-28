namespace WorkTrace.Capture.Windows.Uia;

/// <summary>Conversion between file URLs and Windows paths (local and UNC).</summary>
internal static class FileUrls
{
    /// <summary>
    /// "file:///C:/a%20b/c.xlsx" -> "C:\a b\c.xlsx"; "file://server/share/x" -> "\\server\share\x".
    /// Plain paths are returned unchanged. Anything else (http, shell namespaces) fails.
    /// </summary>
    public static bool TryToPath(string? value, out string path)
    {
        path = "";
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var text = value.Trim();
        if (IsWindowsPath(text))
        {
            path = text;
            return true;
        }

        if (!text.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || !uri.IsFile)
        {
            return false;
        }

        var local = uri.LocalPath;
        if (!IsWindowsPath(local))
        {
            return false;
        }

        path = local;
        return true;
    }

    /// <summary>Drive-rooted ("C:\...") or UNC ("\\server\share...") path; excludes "\\?\" and shell GUID paths.</summary>
    public static bool IsWindowsPath(string text)
    {
        if (text.Length >= 3 && char.IsAsciiLetter(text[0]) && text[1] == ':' && text[2] is '\\' or '/')
        {
            return true;
        }

        return text.Length >= 5
            && text.StartsWith(@"\\", StringComparison.Ordinal)
            && text[2] is not ('?' or '.' or '\\')
            && text.IndexOf('\\', 2) > 2;
    }

    /// <summary>"\\server\share\dir" -> "\\server\share"; null for non-UNC paths.</summary>
    public static string? UncRoot(string path)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal) || !IsWindowsPath(path))
        {
            return null;
        }

        var serverEnd = path.IndexOf('\\', 2);
        var shareEnd = path.IndexOf('\\', serverEnd + 1);
        if (serverEnd + 1 >= path.Length)
        {
            return null;
        }

        return shareEnd < 0 ? path : path[..shareEnd];
    }
}

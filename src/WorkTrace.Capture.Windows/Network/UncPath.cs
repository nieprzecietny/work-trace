namespace WorkTrace.Capture.Windows.Networking;

internal static class UncPath
{
    /// <summary>
    /// Reduces a UNC path (\\server\share\..., or \\?\UNC\server\share\...) to its root \\server\share and the
    /// server host. WebDAV decorations ("server@SSL@8443") are stripped from the host. False for anything else.
    /// </summary>
    internal static bool TryGetShareRoot(string? path, out string root, out string host)
    {
        root = "";
        host = "";
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var text = path.Trim().Replace('/', '\\');
        if (text.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            text = @"\\" + text[8..];
        }
        else if (text.StartsWith(@"\\?\", StringComparison.Ordinal) || text.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return false;
        }

        if (!text.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = text[2..].Split('\\', 3);
        if (parts.Length < 2 || parts[0].Length == 0 || parts[1].Length == 0)
        {
            return false;
        }

        var at = parts[0].IndexOf('@', StringComparison.Ordinal);
        host = at > 0 ? parts[0][..at] : parts[0];
        if (host.Length == 0)
        {
            return false;
        }

        root = $@"\\{parts[0]}\{parts[1]}";
        return true;
    }

    /// <summary>Administrative IPC share: an SMB session, not a share the user works in.</summary>
    internal static bool IsIpcShare(string share) => share.Equals("IPC$", StringComparison.OrdinalIgnoreCase);
}

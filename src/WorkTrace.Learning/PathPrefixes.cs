using WorkTrace.Core.Model;

namespace WorkTrace.Learning;

/// <summary>Directory prefixes of local and UNC paths, lower-case, each ending with a backslash.</summary>
internal static class PathPrefixes
{
    /// <summary>
    /// Prefixes from the shallowest (root plus one directory) to the deepest directory. For a document the file
    /// name is not part of any prefix; for an Explorer location the location itself is a directory.
    /// Drive roots and UNC share roots alone are not returned (the share is a key of its own).
    /// </summary>
    public static IReadOnlyList<string> Of(string? path, bool isDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return [];
        }

        var normalized = path.Trim().Replace('/', '\\').ToLowerInvariant();
        string root;
        string rest;
        if (normalized.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = normalized[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                return [];
            }

            root = $@"\\{parts[0]}\{parts[1]}\";
            rest = string.Join('\\', parts.Skip(2));
        }
        else if (normalized.Length >= 2 && normalized[1] == ':')
        {
            root = normalized[..2] + @"\";
            rest = normalized[2..];
        }
        else
        {
            return [];
        }

        var dirs = rest.Split('\\', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (!isDirectory && dirs.Count > 0)
        {
            dirs.RemoveAt(dirs.Count - 1);
        }

        var result = new List<string>(dirs.Count);
        var current = root;
        foreach (var dir in dirs)
        {
            current += dir + @"\";
            result.Add(current);
        }

        return result;
    }

    public static bool IsDirectory(SignalFeatures features) => features.Source == SignalSource.ExplorerPath;

    /// <summary>Number of directories below the root in a prefix returned by <see cref="Of"/>.</summary>
    public static int Depth(string prefix) => prefix.Count(ch => ch == '\\') - (prefix.StartsWith(@"\\", StringComparison.Ordinal) ? 4 : 1);
}

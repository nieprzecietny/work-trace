using System.Text;

namespace WorkTrace.Capture.Windows.Processes;

/// <summary>
/// Minimal extraction from an already redacted command line: only what the .rdp file and PuTTY registry lookups
/// need. Full command-line parsing (user@host, -P, /v:) belongs to the normalizer.
/// </summary>
internal static class CommandLineHints
{
    /// <summary>Splits a Windows command line roughly like CommandLineToArgvW (quotes and backslash-quote escapes).</summary>
    internal static List<string> Split(string commandLine)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;
        for (var i = 0; i < commandLine.Length; i++)
        {
            var c = commandLine[i];
            if (c == '\\')
            {
                var start = i;
                while (i < commandLine.Length && commandLine[i] == '\\')
                {
                    i++;
                }

                var slashes = i - start;
                if (i < commandLine.Length && commandLine[i] == '"')
                {
                    current.Append('\\', slashes / 2);
                    if (slashes % 2 == 1)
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
                    current.Append('\\', slashes);
                    i--;
                }

                hasToken = true;
                continue;
            }

            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
                continue;
            }

            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }

                continue;
            }

            current.Append(c);
            hasToken = true;
        }

        if (hasToken)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    /// <summary>The first argument (after the executable) that names a .rdp file.</summary>
    internal static string? FindRdpFile(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        return Split(commandLine).Skip(1).FirstOrDefault(token => token.EndsWith(".rdp", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// PuTTY / KiTTY / plink saved-session name: "-load name", or PuTTY's "@name" form in which the whole rest of
    /// the command line is the session name.
    /// </summary>
    internal static string? FindPuttySession(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        var rest = AfterExecutable(commandLine).Trim();
        if (rest.StartsWith('@'))
        {
            var name = rest[1..].Trim();
            return name.Length > 0 ? name : null;
        }

        var tokens = Split(commandLine);
        for (var i = 1; i < tokens.Count - 1; i++)
        {
            if (tokens[i].Equals("-load", StringComparison.OrdinalIgnoreCase) && tokens[i + 1].Length > 0)
            {
                return tokens[i + 1];
            }
        }

        return null;
    }

    /// <summary>The raw text after the first (executable) token.</summary>
    internal static string AfterExecutable(string commandLine)
    {
        var text = commandLine.TrimStart();
        if (text.Length == 0)
        {
            return "";
        }

        int end;
        if (text[0] == '"')
        {
            end = text.IndexOf('"', 1);
            end = end < 0 ? text.Length : end + 1;
        }
        else
        {
            end = 0;
            while (end < text.Length && !char.IsWhiteSpace(text[end]))
            {
                end++;
            }
        }

        return text[end..];
    }
}

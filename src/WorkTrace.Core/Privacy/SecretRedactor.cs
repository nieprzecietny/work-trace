using System.Text.RegularExpressions;

namespace WorkTrace.Core.Privacy;

/// <summary>
/// Removes credentials from text before it travels anywhere beyond the collector that read it.
/// Collectors call <see cref="RedactCommandLine"/> on every command line as the very first step.
/// The signature is a frozen contract; the pattern set may grow.
/// </summary>
public static partial class SecretRedactor
{
    public const string Mask = "***";

    /// <summary>Masks password-like arguments and URL credentials. Null or empty input returns "".</summary>
    public static string RedactCommandLine(string? commandLine)
    {
        if (string.IsNullOrEmpty(commandLine))
        {
            return "";
        }

        var text = SwitchWithValue().Replace(commandLine, m => $"{m.Groups["switch"].Value}{m.Groups["sep"].Value}{Mask}");
        text = KeyValue().Replace(text, m => $"{m.Groups["key"].Value}{m.Groups["sep"].Value}{Mask}");
        text = UrlCredentials().Replace(text, m => $"{m.Groups["scheme"].Value}{m.Groups["user"].Value}:{Mask}@");
        return text;
    }

    // -pw secret | -pw "secret" | --password secret | --password=secret | -passphrase x | sshpass -p x | /p:x
    [GeneratedRegex(
        """(?<switch>(?<![\w-])(?:-pw|-pwfile|--password|--passphrase|-passphrase|--pass|--token|--secret|--api-key|(?<=sshpass\s+)-p|/p(?=:)|/password(?=:)))(?<sep>\s+|=|:)(?:"[^"]*"|'[^']*'|\S+)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SwitchWithValue();

    // password=secret | pwd=secret | token=secret (connection strings, query strings)
    [GeneratedRegex(
        """(?<key>\b(?:password|passwd|pwd|token|secret|apikey|api_key|access_key))(?<sep>\s*=\s*)(?:"[^"]*"|'[^']*'|[^\s;&]+)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyValue();

    // scheme://user:secret@host
    [GeneratedRegex(
        """(?<scheme>\b[a-z][a-z0-9+.-]*://)(?<user>[^\s:/@]+):[^\s/@]+@""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlCredentials();
}

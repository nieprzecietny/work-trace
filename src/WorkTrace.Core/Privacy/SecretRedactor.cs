using System.Text.RegularExpressions;

namespace WorkTrace.Core.Privacy;

/// <summary>
/// Removes credentials from text before it travels anywhere beyond the collector that read it.
/// Collectors call <see cref="RedactCommandLine"/> on every command line as the very first step.
/// The signature is a frozen contract; the pattern set may grow.
/// </summary>
/// <remarks>
/// Covered, each with the value masked as <see cref="Mask"/> (quoted values entirely, unterminated quotes up to the end):
/// <list type="bullet">
/// <item>Short switches: <c>-pw</c>, <c>-pwfile</c>, <c>-pass</c> (KiTTY, openssl), <c>-passin</c>/<c>-passout</c>,
/// <c>-password</c>, <c>-passwd</c>, <c>-passphrase</c>, <c>-pwd</c> with a space, '=' or ':'.</item>
/// <item>Long switches whose name contains password / passphrase / secret / token / api-key / access-key /
/// private-key / client-secret / credential (<c>--password=x</c>, <c>--db-password x</c>, <c>-Password:$x</c>,
/// <c>-Djavax.net.ssl.keyStorePassword=x</c>); <c>--password-stdin</c> takes no value and stays.</item>
/// <item>Windows switches <c>/p:</c>, <c>/pw:</c>, <c>/pass:</c>, <c>/password:</c>, <c>/passphrase:</c>, <c>/secret:</c>, <c>/token:</c>, <c>/key:</c>.</item>
/// <item>Program-specific: <c>sshpass -p</c> (also glued), <c>psexec -p</c>, <c>sqlcmd/osql/bcp -P</c>, <c>mysql -pX</c>,
/// <c>7z/rar -pX</c>, <c>zip/unzip -P</c>, <c>schtasks /rp /p</c>, <c>net use ... password</c>, <c>net user name password</c>,
/// <c>ConvertTo-SecureString "x"</c>, <c>-u user:password</c> (curl and alike).</item>
/// <item>key=value pairs (connection and query strings, environment): password, pwd, secret, token, apikey, sig, ...;
/// JSON <c>"password": "x"</c>.</item>
/// <item>URL credentials <c>scheme://user:secret@host</c> and token-only userinfo <c>https://TOKEN@host</c>.</item>
/// <item>Authorization headers and Bearer tokens; well-known token shapes (AWS, GitHub, GitLab, Slack, JWT, ...).</item>
/// </list>
/// Over-redaction is accepted; a regex timeout masks the whole text. Applying the redactor twice changes nothing.
/// </remarks>
public static partial class SecretRedactor
{
    public const string Mask = "***";

    private const int Timeout = 250;

    // A value: double-quoted (possibly unterminated), single-quoted, or a bare run. Never an already-masked value.
    private const string Value = """(?<v>(?!\*\*\*)(?:"[^"]*"?|'[^']*'?|[^\s"']\S*))""";

    // The program of a program-specific rule, then anything up to the switch.
    private const string Before = @"""?\s(?:[^\r\n]*?\s)?""?)";

    // A glued value ("-pSECRET"): stops at a quote so a quoted argument keeps its closing quote.
    private const string GluedValue = """(?<v>(?!\*\*\*)(?:"[^"]*"?|[^\s"']+))""";

    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>Masks password-like arguments and URL credentials. Null or empty input returns "".</summary>
    public static string RedactCommandLine(string? commandLine)
    {
        if (string.IsNullOrEmpty(commandLine))
        {
            return "";
        }

        try
        {
            var text = commandLine;
            text = QuotedSwitch().Replace(text, m => $"\"{m.Groups["sw"].Value}{m.Groups["sep"].Value}{Mask}");
            text = UrlCredentials().Replace(text, m => $"{m.Groups["scheme"].Value}{m.Groups["user"].Value}:{Mask}@");
            text = UrlToken().Replace(text, m => $"{m.Groups["scheme"].Value}{Mask}@");
            foreach (var regex in SwitchRules)
            {
                text = regex.Replace(text, KeepPrefix);
            }

            text = KeyValue().Replace(text, m => IsSettingName(m.Groups["sw"].Value) ? m.Value : KeepPrefix(m));
            text = JsonKey().Replace(text, KeepPrefix);

            text = UserColonPassword().Replace(text, KeepPrefix);
            text = TokenShapes().Replace(text, Mask);
            return text;
        }
        catch (RegexMatchTimeoutException)
        {
            return Mask;
        }
    }

    private static readonly Regex[] SwitchRules =
    [
        ShortSwitch(), LongSwitch(), SlashSwitch(),
        Sshpass(), Psexec(), Sqlcmd(), Mysql(), SevenZip(), Zip(), Schtasks(), NetUse(), NetUseAfterUser(), NetUser(),
        SecureString(), AuthorizationHeader(), Bearer(), ApiKeyHeader(),
    ];

    private static string KeepPrefix(Match m) =>
        m.Groups["pre"].Value + m.Groups["sw"].Value + m.Groups["sep"].Value + Mask;

    // Settings that name a password feature rather than carry one ("-o PasswordAuthentication=no").
    private static bool IsSettingName(string key) =>
        key.EndsWith("Authentication", StringComparison.OrdinalIgnoreCase)
        || key.EndsWith("Prompt", StringComparison.OrdinalIgnoreCase)
        || key.EndsWith("Policy", StringComparison.OrdinalIgnoreCase);

    // "--password=a b" with the quotes around the whole argument.
    [GeneratedRegex(
        @"""(?<sw>(?:--?|/)[\w.-]*?(?:password|passwd|passphrase|pwd|secret|token|api-?key|pw|pass))(?<sep>[=:])(?!\*\*\*)[^""]*(?="")",
        IgnoreCase, Timeout)]
    private static partial Regex QuotedSwitch();

    // scheme://user:secret@host (the secret may contain '@'; the last '@' before the host wins).
    [GeneratedRegex(
        """(?<scheme>\b[a-z][a-z0-9+.-]*://)(?<user>[^\s:/@"']*):(?!\*\*\*@)[^\s/"']*@""",
        IgnoreCase, Timeout)]
    private static partial Regex UrlCredentials();

    // https://ghp_xxx@github.com: a long user part without a password is a token.
    [GeneratedRegex(
        """(?<scheme>\b(?:https?|ftps?|git\+https?)://)(?!\*\*\*@)[^\s:/@"']{16,}@""",
        IgnoreCase, Timeout)]
    private static partial Regex UrlToken();

    [GeneratedRegex(
        """(?<sw>(?<![\w-])-(?:pwfile|pw|passphrase|passwd|password|passin|passout|pass|pwd))(?![\w-])(?<sep>\s+|=|:)""" + Value,
        IgnoreCase, Timeout)]
    private static partial Regex ShortSwitch();

    [GeneratedRegex(
        """(?<sw>(?<![\w-])--?(?=[a-z])[\w.-]*?(?:password|passwd|passphrase|secret|token|api-?key|access-?key|private-?key|client-?secret|credentials?)[\w.-]*)(?<!stdin)(?<!-prompt)(?<sep>=|:|\s+(?!-))""" + Value,
        IgnoreCase, Timeout)]
    private static partial Regex LongSwitch();

    [GeneratedRegex(
        """(?<sw>(?<=^|[\s"])/(?:p|pw|pwd|pass|password|passphrase|secret|token|key|apikey))(?<sep>[:=])""" + Value,
        IgnoreCase, Timeout)]
    private static partial Regex SlashSwitch();

    [GeneratedRegex("""(?<pre>(?i:\bsshpass(?:\.exe)?)""" + Before + """(?<sw>-p)(?<sep>\s*)""" + Value, RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex Sshpass();

    [GeneratedRegex("""(?<pre>(?i:\b(?:psexec64|psexec|paexec)(?:\.exe)?)""" + Before + """(?<sw>(?i:-p))(?<sep>\s+)""" + Value, RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex Psexec();

    [GeneratedRegex("""(?<pre>(?i:\b(?:sqlcmd|osql|isql|bcp)(?:\.exe)?)""" + Before + """(?<sw>-P)(?<sep>\s*)""" + Value, RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex Sqlcmd();

    // mysql -pSECRET (glued only: "-p" alone prompts, "-P" is the port).
    [GeneratedRegex(
        """(?<pre>(?i:\b(?:mysql|mysqldump|mysqladmin|mysqlimport|mysqlsh|mariadb|mariadb-dump)(?:\.exe)?)""" + Before + """(?<sw>-p)""" + GluedValue,
        RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex Mysql();

    [GeneratedRegex(
        """(?<pre>(?i:\b(?:7z|7za|7zr|7zg|rar|winrar|unrar)(?:\.exe)?)""" + Before + """(?<sw>(?i:-h?p))""" + GluedValue,
        RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex SevenZip();

    [GeneratedRegex("""(?<pre>(?i:\b(?:zip|unzip)(?:\.exe)?)""" + Before + """(?<sw>-P)(?<sep>\s+)""" + Value, RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex Zip();

    [GeneratedRegex("""(?<pre>(?i:\bschtasks(?:\.exe)?)""" + Before + """(?<sw>(?i:/rp|/p))(?<sep>\s+)(?!/)""" + Value, RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex Schtasks();

    // net use [X: | *] \\server\share PASSWORD [/user:...]
    [GeneratedRegex("""(?<pre>\bnet(?:\.exe)?\s+use\s+(?:(?:[a-z]:|\*)\s+)?\\\\\S+\s+)(?!/)""" + Value, IgnoreCase, Timeout)]
    private static partial Regex NetUse();

    // net use \\server\share /user:name PASSWORD
    [GeneratedRegex("""(?<pre>\bnet(?:\.exe)?\s+use\s+[^\r\n]*?/user:(?:"[^"]*"|\S+)\s+)(?!/)""" + Value, IgnoreCase, Timeout)]
    private static partial Regex NetUseAfterUser();

    // net user NAME PASSWORD
    [GeneratedRegex("""(?<pre>\bnet(?:\.exe)?\s+user\s+(?!/)(?:"[^"]*"|\S+)\s+)(?!/)""" + Value, IgnoreCase, Timeout)]
    private static partial Regex NetUser();

    [GeneratedRegex("""(?<pre>\bConvertTo-SecureString\s+(?:-String\s+)?)(?!-)""" + Value, IgnoreCase, Timeout)]
    private static partial Regex SecureString();

    // password=secret | Pwd=secret; | ?token=x&sig=y | PGPASSWORD=x | AWS_SECRET_ACCESS_KEY=x
    [GeneratedRegex(
        """(?<sw>(?<![\w.-])(?:[\w.-]*?(?:password|passwd|passphrase|pwd|secret|token|apikey|api_key|api-key|accountkey|sharedaccesskey|accesskey|access_key|privatekey|private_key|clientsecret|client_secret|credential)[\w.-]*|sig))(?<sep>\s*=\s*)(?<v>(?!\*\*\*)(?:"[^"]*"?|'[^']*'?|[^\s;&"']+))""",
        IgnoreCase, Timeout)]
    private static partial Regex KeyValue();

    [GeneratedRegex(
        """(?<pre>"[^"\s]*(?:password|passwd|secret|token|apikey|api_key)[^"\s]*"\s*:\s*)(?<v>(?!"\*\*\*)"[^"]*"?)""",
        IgnoreCase, Timeout)]
    private static partial Regex JsonKey();

    [GeneratedRegex(
        """(?<pre>\b(?:Proxy-)?Authorization\s*[:=]\s*(?:(?:Bearer|Basic|Token|Digest|Negotiate|NTLM|Bot)\s+)?)(?<v>(?!\*\*\*)(?!(?:Bearer|Basic|Token|Digest|Negotiate|NTLM|Bot)\s)[^\s"']+)""",
        IgnoreCase, Timeout)]
    private static partial Regex AuthorizationHeader();

    [GeneratedRegex("""(?<pre>\bBearer\s+)(?<v>(?!\*\*\*)[A-Za-z0-9._~+/=-]{8,})""", IgnoreCase, Timeout)]
    private static partial Regex Bearer();

    [GeneratedRegex(
        """(?<pre>\b(?:x-[\w-]*(?:key|token|secret|auth)[\w-]*|api-?key)\s*:\s*)(?<v>(?!\*\*\*)[^\s"']+)""",
        IgnoreCase, Timeout)]
    private static partial Regex ApiKeyHeader();

    // -u user:password / --user=user:password (curl, wget, httpie and alike).
    [GeneratedRegex(
        """(?<pre>(?<![\w-])(?:-u|-U|--user|--proxy-user)(?:\s+|=)"?[^\s:"']+:)(?<v>(?!\*\*\*)[^\s"']+)""",
        RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex UserColonPassword();

    [GeneratedRegex(
        """\b(?:AKIA|ASIA)[0-9A-Z]{16}\b|\bgh[pousr]_[A-Za-z0-9]{30,}|\bgithub_pat_[A-Za-z0-9_]{30,}|\bglpat-[A-Za-z0-9_-]{20,}|\bxox[abposr]-[A-Za-z0-9-]{10,}|\bsk-(?:ant-|proj-)?[A-Za-z0-9_-]{20,}|\b[rs]k_(?:live|test)_[A-Za-z0-9]{16,}|\beyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}|\bAIza[0-9A-Za-z_-]{35}|\bnpm_[A-Za-z0-9]{36}""",
        RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex TokenShapes();
}

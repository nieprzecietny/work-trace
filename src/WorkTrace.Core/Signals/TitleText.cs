using System.Text;
using System.Text.RegularExpressions;

namespace WorkTrace.Core.Signals;

/// <summary>Title cleanup heuristics used by the normalizer. English and Polish Windows wording.</summary>
internal static partial class TitleText
{
    /// <summary>Display names and title-based keys are capped at this many characters.</summary>
    public const int MaxLength = 200;

    private const int Timeout = 200;

    /// <summary>
    /// Removes invisible / bidi characters, collapses whitespace, strips unread counters ("(3) ", "[12] ",
    /// "Inbox (5)"), dirty markers ("*", "●") and "(Not Responding)". Does not cap the length.
    /// </summary>
    public static string Clean(string? title)
    {
        if (string.IsNullOrEmpty(title))
        {
            return "";
        }

        var builder = new StringBuilder(title.Length);
        var pendingSpace = false;
        foreach (var ch in title)
        {
            if (IsInvisible(ch))
            {
                continue;
            }

            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(ch);
        }

        var text = builder.ToString();
        text = NotResponding().Replace(text, "");
        for (var pass = 0; pass < 3; pass++)
        {
            var before = text;
            text = LeadingCounter().Replace(text, "");
            text = LeadingDirty().Replace(text, "");
            if (ReferenceEquals(before, text) || before == text)
            {
                break;
            }
        }

        text = MailboxCounter().Replace(text, "$1");
        text = DirtyBeforeSeparator().Replace(text, "");
        text = TrailingDirty().Replace(text, "");
        return text.Trim();
    }

    /// <summary><see cref="Clean"/> plus the length cap.</summary>
    public static string Normalize(string? title) => Cap(Clean(title), MaxLength);

    public static string Cap(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        var cut = max - 1;
        if (char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }

        return string.Concat(text.AsSpan(0, cut).TrimEnd(), "…");
    }

    /// <summary>Strips " - Google Chrome", " - Profile 1 - Microsoft Edge", " — Mozilla Firefox" and Edge's "and N more pages".</summary>
    public static string StripBrowserSuffix(string cleanedTitle)
    {
        var text = BrowserSuffix().Replace(cleanedTitle, "");
        text = MorePages().Replace(text, "");
        return text.Trim();
    }

    /// <summary>True when the browser title says the window is incognito / InPrivate / private browsing.</summary>
    public static bool HasPrivateBrowsingMarker(string? rawTitle)
    {
        if (string.IsNullOrEmpty(rawTitle))
        {
            return false;
        }

        var cleaned = Clean(rawTitle);
        var tail = cleaned.Length > 80 ? cleaned[^80..] : cleaned;
        return PrivateMarker().IsMatch(tail);
    }

    /// <summary>A title that is itself a URL (untitled pages show their address).</summary>
    public static bool LooksLikeUrl(string text) => UrlLike().IsMatch(text);

    /// <summary>Strips " - Excel", " - Word", "[Compatibility Mode]", "- Saved" and similar from an Office title.</summary>
    public static string StripOfficeSuffix(string cleanedTitle)
    {
        var text = OfficeSuffix().Replace(cleanedTitle, "");
        text = OfficeSaveState().Replace(text, "");
        text = OfficeBracketState().Replace(text, "");
        return text.Trim();
    }

    /// <summary>Strips " - File Explorer" / " — Eksplorator plików" and "and N more tabs".</summary>
    public static string StripExplorerSuffix(string cleanedTitle)
    {
        var text = ExplorerSuffix().Replace(cleanedTitle, "");
        text = MoreTabs().Replace(text, "");
        return text.Trim();
    }

    /// <summary>
    /// Strips "Administrator: ", "Select "/"Zaznacz " (console selection mode) prefixes and the shell a classic
    /// console puts in front of the running command ("C:\Windows\system32\cmd.exe - ssh admin@host").
    /// </summary>
    public static string StripConsolePrefix(string cleanedTitle) => ConsolePrefix().Replace(cleanedTitle, "").Trim();

    /// <summary>"name - PuTTY", "name - KiTTY (inactive)" -> name; otherwise null.</summary>
    public static string? PuttyTitleSubject(string cleanedTitle)
    {
        var match = PuttySuffix().Match(cleanedTitle);
        return match.Success ? match.Groups["name"].Value.Trim() : null;
    }

    /// <summary>"host - Remote Desktop Connection" (en) / "host - Podłączanie pulpitu zdalnego" (pl) -> the part before.</summary>
    public static string? RdpTitleSubject(string cleanedTitle)
    {
        var match = RdpSuffix().Match(cleanedTitle);
        return match.Success ? match.Groups["name"].Value.Trim() : null;
    }

    /// <summary>A <c>user@host</c> at the start of a title (also "[user@host dir]$" and after "ssh ").</summary>
    public static (string User, string Host)? FindUserHost(string cleanedTitle)
    {
        var match = UserAtHost().Match(cleanedTitle);
        return match.Success ? (match.Groups["user"].Value, match.Groups["host"].Value.TrimEnd('.')) : null;
    }

    /// <summary>The working directory shown in a shell title: "user@host: ~/dir", "PS C:\src>", "C:\src\acme".</summary>
    public static string? FindWorkingDirectory(string cleanedTitle)
    {
        var unix = UnixCwd().Match(cleanedTitle);
        if (unix.Success)
        {
            return unix.Groups["path"].Value.TrimEnd('$', '#', '>', ' ');
        }

        var windows = WindowsCwd().Match(cleanedTitle);
        if (!windows.Success)
        {
            return null;
        }

        var path = windows.Groups["path"].Value.Trim().TrimEnd('>', '$', '#').Trim();
        return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? null : path;
    }

    private static bool IsInvisible(char ch) => ch is
        '\u00AD' or (>= '\u200B' and <= '\u200F') or (>= '\u202A' and <= '\u202E') or
        (>= '\u2060' and <= '\u2064') or '\u2066' or '\u2067' or '\u2068' or '\u2069' or '\uFEFF';

    [GeneratedRegex(@"\s*\((?:Not Responding|Nie odpowiada|Brak odpowiedzi)\)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex NotResponding();

    [GeneratedRegex(@"^(?:\(\d{1,5}\+?\)|\[\d{1,5}\+?\])\s*", RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex LeadingCounter();

    [GeneratedRegex(@"^[*●•]\s*", RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex LeadingDirty();

    [GeneratedRegex(@"^((?:Inbox|Odebrane|Skrzynka odbiorcza)\s)\(\d{1,6}\+?\)\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex MailboxCounter();

    [GeneratedRegex(@"(?<=\S)\s?[*●](?=\s[-–—|]\s)", RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex DirtyBeforeSeparator();

    [GeneratedRegex(@"\s*[*●]$", RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex TrailingDirty();

    [GeneratedRegex(
        @"(?:^|\s)[-–—]\s(?:(?:[^-–—]{1,60}\s[-–—]\s)?Microsoft\s?Edge|Google Chrome|Mozilla Firefox|Firefox|Brave|Opera(?: GX)?|Vivaldi|Chromium|LibreWolf|Waterfox|Floorp|Yandex(?: Browser)?|Internet Explorer|Thorium|Zen Browser)(?:\s?(?:\([^)]*\)|InPrivate|Private Browsing|Prywatne przeglądanie|Przeglądanie prywatne|Beta|Dev|Canary|Nightly|Developer Edition))*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex BrowserSuffix();

    [GeneratedRegex(
        @"\s(?:and \d+ more (?:pages?|tabs?)|i (?:jeszcze )?\d+ (?:inn(?:a|e|ych) )?(?:stron(?:a|y)?|kart(?:a|y)?)|i \d+ więcej (?:stron|kart))\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex MorePages();

    [GeneratedRegex(
        @"InPrivate|Incognito|Private Browsing|Private Window|Prywatne przeglądanie|Przeglądanie prywatne|Okno prywatne|tryb prywatny|trybie prywatnym",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex PrivateMarker();

    [GeneratedRegex(
        @"^(?:[a-z][a-z0-9+.-]*://\S*|www\.\S+|[\w-]+(?:\.[\w-]+)+(?::\d+)?/\S*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex UrlLike();

    [GeneratedRegex(
        @"(?:^|\s)[-–—]\s(?:Microsoft\s)?(?:Excel|Word|PowerPoint|Visio(?: Professional)?|Project|Access|OneNote|Publisher)(?:\s.*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex OfficeSuffix();

    [GeneratedRegex(
        @"\s[-–—•]\s(?:Saved|Saving|Zapisano|Zapisywanie|AutoSave|Autozapis|Last Modified|Ostatnia modyfikacja)\b.*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex OfficeSaveState();

    [GeneratedRegex(
        @"\s*\[(?:Compatibility Mode|Tryb zgodności|Read-Only|Tylko do odczytu|Protected View|Widok chroniony|Shared|Udostępniony|Group|Grupa|AutoRecovered|Autoodzyskane|Repaired|Naprawiony)\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex OfficeBracketState();

    [GeneratedRegex(@"(?:^|\s)[-–—]\s(?:File Explorer|Eksplorator plików|Windows Explorer)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex ExplorerSuffix();

    [GeneratedRegex(
        @"\s(?:and \d+ more tabs?|i (?:jeszcze )?\d+ (?:inn(?:a|e|ych) )?kart(?:a|y)?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex MoreTabs();

    [GeneratedRegex(
        @"^(?:Administrator:\s*|(?:Select|Mark|Zaznacz)\s+)*(?:(?:[A-Za-z]:\\(?:[^\\/:*?""<>|\r\n]+\\)*)?[^\\/:*?""<>|\s]+\.exe\s+-\s+)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex ConsolePrefix();

    [GeneratedRegex(@"^(?<name>.+?)\s[-–—]\s(?:PuTTY|KiTTY|PuTTYtel)(?:\s\((?:inactive|nieaktywne)\))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex PuttySuffix();

    [GeneratedRegex(
        @"^(?<name>.+?)\s[-–—]\s(?:Remote Desktop Connection|Remote Desktop|Podłączanie pulpitu zdalnego|Połączenie pulpitu zdalnego|Połączenie z pulpitem zdalnym|Pulpit zdalny)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex RdpSuffix();

    [GeneratedRegex(
        @"(?:^|^\[|^ssh\s+(?:-\S+\s+)*)(?<user>[A-Za-z_][\w.$-]{0,63})@(?<host>[A-Za-z0-9](?:[\w-]{0,62})(?:\.[\w-]{1,63})*)(?=$|[\s:\]~/#$>])",
        RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex UserAtHost();

    [GeneratedRegex(@"@[\w.-]+(?::\s?|\s)(?<path>~[^\s\]]*|/[^\s\]]*)", RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex UnixCwd();

    [GeneratedRegex(@"(?<path>(?:[A-Za-z]:\\|\\\\[^\\\s]+\\)[^<>""|?*\r\n]*)", RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex WindowsCwd();
}

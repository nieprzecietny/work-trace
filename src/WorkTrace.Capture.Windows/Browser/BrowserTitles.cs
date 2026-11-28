using System.Text.RegularExpressions;
using WorkTrace.Capture.Windows.Uia;

namespace WorkTrace.Capture.Windows.Browser;

/// <summary>Pure helpers for browser window titles, tab names and address-bar text.</summary>
internal static partial class BrowserTitles
{
    private static readonly string[] Separators = [" - ", " — ", " – "];

    /// <summary>
    /// Wording browsers put into the window title of a private window (English and Polish UI).
    /// Matched case-insensitively anywhere in the title: a page whose title merely mentions one of them is treated
    /// as private too, which errs on the safe side.
    /// </summary>
    private static readonly string[] PrivateTitleMarkers =
    [
        // Chrome / Brave / Vivaldi / Opera
        "(Incognito)", "Incognito -", "- Incognito", "(Tryb incognito)", "Tryb incognito",
        "(Private)", "Private window", "(Prywatne)", "Okno prywatne", "Prywatne okno",
        // Edge
        "InPrivate",
        // Firefox
        "Private Browsing", "Przeglądanie prywatne", "Prywatne przeglądanie", "Tryb prywatny", "(tryb prywatny)",
    ];

    /// <summary>
    /// Accessible names of toolbar buttons that only private windows show (Chrome's "Incognito" avatar, Edge's
    /// "InPrivate" badge, Firefox's private-browsing indicator). Prefix match, case-insensitive.
    /// </summary>
    private static readonly string[] PrivateIndicatorPrefixes =
    [
        "Incognito", "Tryb incognito", "InPrivate", "Przeglądanie InPrivate", "Private browsing", "Przeglądanie prywatne",
        "Prywatne przeglądanie", "Okno prywatne", "Prywatne okno", "Private window",
    ];

    public static bool IsPrivateTitle(string windowTitle) =>
        PrivateTitleMarkers.Any(marker => windowTitle.Contains(marker, StringComparison.OrdinalIgnoreCase));

    public static bool IsPrivateIndicatorName(string accessibleName)
    {
        var name = accessibleName.Trim();
        return name.Length > 0
            && PrivateIndicatorPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>"Page - Work - Google Chrome" -> "Page - Work". A title that is only the brand becomes "".</summary>
    public static string StripBrand(string windowTitle, BrowserInfo browser)
    {
        var title = windowTitle.Trim();
        foreach (var brand in browser.Brands)
        {
            if (title.Equals(brand, StringComparison.OrdinalIgnoreCase))
            {
                return "";
            }

            foreach (var separator in Separators)
            {
                var suffix = separator + brand;
                if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    return title[..^suffix.Length].TrimEnd();
                }
            }
        }

        return title;
    }

    /// <summary>
    /// Removes the state decorations Chromium appends to a tab's accessible name ("Page - Memory usage - 20.2 MB",
    /// "Page - Audio playing", Polish "Page — Użycie pamięci — 20,2 MB"), which would otherwise change over time.
    /// </summary>
    public static string CleanTabName(string tabName)
    {
        var name = tabName.Trim();
        while (true)
        {
            var match = TabDecorationRegex().Match(name);
            if (!match.Success || match.Index == 0)
            {
                return name;
            }

            name = name[..match.Index].TrimEnd();
        }
    }

    /// <summary>
    /// Strips a trailing profile segment that looks like a default browser profile name ("Profile 1", "Profil 2",
    /// "Personal", "Osobisty", "Work", "Praca"), for windows whose profile has not been learned yet.
    /// </summary>
    public static string StripDefaultProfile(string title)
    {
        var match = DefaultProfileRegex().Match(title);
        return match.Success && match.Index > 0 ? title[..match.Index].TrimEnd() : title;
    }

    /// <summary>Edge's "Page and 3 more pages" / Polish "Page i 3 inne strony" -> "Page".</summary>
    public static string StripMorePages(string title)
    {
        var match = MorePagesRegex().Match(title);
        return match.Success ? title[..match.Index].TrimEnd() : title;
    }

    /// <summary>"Page - Work" with profile "Work" -> "Page". Unchanged when the profile is unknown or absent.</summary>
    public static string StripProfile(string title, string? profile)
    {
        if (string.IsNullOrEmpty(profile))
        {
            return title;
        }

        foreach (var separator in Separators)
        {
            var suffix = separator + profile;
            if (title.EndsWith(suffix, StringComparison.Ordinal))
            {
                return title[..^suffix.Length].TrimEnd();
            }
        }

        return title;
    }

    /// <summary>
    /// Learns the profile segment of a window title: brand-stripped "Page and 2 more pages - Work" with the active
    /// tab "Page" gives "Work". Null when the title has no profile segment.
    /// </summary>
    public static string? LearnProfile(string brandStrippedTitle, string activeTabName)
    {
        if (activeTabName.Length == 0 || !brandStrippedTitle.StartsWith(activeTabName, StringComparison.Ordinal))
        {
            return null;
        }

        var rest = brandStrippedTitle[activeTabName.Length..];
        var more = MorePagesPrefixRegex().Match(rest);
        if (more.Success)
        {
            rest = rest[more.Length..];
        }

        foreach (var separator in Separators)
        {
            if (rest.StartsWith(separator, StringComparison.Ordinal))
            {
                var profile = rest[separator.Length..].Trim();
                return profile.Length > 0 ? profile : null;
            }
        }

        return null;
    }

    /// <summary>
    /// The active tab's page title as far as the window title tells it. With an unknown (null) profile, a segment
    /// that looks like a default profile name is stripped.
    /// </summary>
    public static string DeriveActiveTitle(string windowTitle, BrowserInfo browser, string? profile)
    {
        var title = StripBrand(windowTitle, browser);
        title = profile is null ? StripDefaultProfile(title) : StripProfile(title, profile);
        return StripMorePages(title);
    }

    /// <summary>
    /// Index of the tab the window title refers to: exact name first, then the longest tab name that the derived title
    /// starts with (title carries extra text), then a tab name that starts with the derived title (tab carries extra
    /// text such as "- Audio playing"). -1 when nothing matches.
    /// </summary>
    public static int MatchTab(IReadOnlyList<string> tabNames, string derivedTitle)
    {
        if (derivedTitle.Length == 0)
        {
            return -1;
        }

        for (var i = 0; i < tabNames.Count; i++)
        {
            if (tabNames[i].Equals(derivedTitle, StringComparison.Ordinal))
            {
                return i;
            }
        }

        var best = -1;
        for (var i = 0; i < tabNames.Count; i++)
        {
            var name = tabNames[i];
            if (name.Length > 0 && derivedTitle.StartsWith(name, StringComparison.Ordinal)
                && (best < 0 || name.Length > tabNames[best].Length))
            {
                best = i;
            }
        }

        if (best >= 0)
        {
            return best;
        }

        for (var i = 0; i < tabNames.Count; i++)
        {
            if (tabNames[i].StartsWith(derivedTitle, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Address-bar text to a URL: keeps text with a scheme, adds https:// to a bare host ("example.com/x"), and
    /// rejects text that is not an address (a search being typed, empty). Local paths become file URLs.
    /// </summary>
    public static string? NormalizeAddress(string? addressBarText)
    {
        if (string.IsNullOrWhiteSpace(addressBarText))
        {
            return null;
        }

        var text = addressBarText.Trim();
        if (text.Contains(' ', StringComparison.Ordinal))
        {
            return null;
        }

        if (SchemeRegex().IsMatch(text))
        {
            return text;
        }

        if (FileUrls.IsWindowsPath(text))
        {
            return new Uri(text).AbsoluteUri;
        }

        var hostEnd = text.IndexOfAny(['/', '?', '#']);
        var host = hostEnd < 0 ? text : text[..hostEnd];
        var hostOnly = host.Split(':')[0];
        if (hostOnly.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || (hostOnly.Contains('.', StringComparison.Ordinal) && Uri.CheckHostName(hostOnly) != UriHostNameType.Unknown))
        {
            var candidate = "https://" + text;
            return Uri.TryCreate(candidate, UriKind.Absolute, out _) ? candidate : null;
        }

        return null;
    }

    [GeneratedRegex(@"\s+(and\s+\d+\s+more\s+(pages?|tabs?)|i\s+(jeszcze\s+)?\d+\s+(inn\w*\s+)?(stron\w*|kart\w*))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MorePagesRegex();

    [GeneratedRegex(@"^\s+(and\s+\d+\s+more\s+(pages?|tabs?)|i\s+(jeszcze\s+)?\d+\s+(inn\w*\s+)?(stron\w*|kart\w*))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MorePagesPrefixRegex();

    [GeneratedRegex(@"\s[-–—]\s((Memory usage|Użycie pamięci|Wykorzystanie pamięci)\s[-–—]\s[\d\s., ]+\s?[KMG]i?B|Audio playing|This tab is playing audio|Odtwarzanie dźwięku|Odtwarza dźwięk|Muted|Tab muted|Wyciszon\w*|Network error|Błąd sieci|Pinned|Przypięt\w*|Crashed|Sleeping|Uśpion\w*|Camera in use|Microphone in use|Recording)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TabDecorationRegex();

    [GeneratedRegex(@"\s[-–—]\s(Profile \d+|Profil \d+|Person \d+|Osoba \d+|Personal|Osobisty|Osobiste|Work|Praca|Służbowy|Default|Domyślny)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DefaultProfileRegex();

    [GeneratedRegex(@"^([a-zA-Z][a-zA-Z0-9+.\-]*://|(about|data|blob|mailto|javascript|view-source):)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SchemeRegex();
}

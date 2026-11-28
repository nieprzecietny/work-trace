using System.Collections.Frozen;

namespace WorkTrace.Core.Signals;

/// <summary>Process-name knowledge used by the normalizer. Process names are lower-case without ".exe".</summary>
public static class KnownApps
{
    /// <summary>Browser processes and their display names. Their Window signals never carry the page title.</summary>
    public static FrozenDictionary<string, string> Browsers { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["chrome"] = "Google Chrome",
        ["msedge"] = "Microsoft Edge",
        ["firefox"] = "Mozilla Firefox",
        ["brave"] = "Brave",
        ["opera"] = "Opera",
        ["opera_gx"] = "Opera GX",
        ["vivaldi"] = "Vivaldi",
        ["chromium"] = "Chromium",
        ["iexplore"] = "Internet Explorer",
        ["arc"] = "Arc",
        ["librewolf"] = "LibreWolf",
        ["waterfox"] = "Waterfox",
        ["floorp"] = "Floorp",
        ["yandex"] = "Yandex Browser",
        ["thorium"] = "Thorium",
        ["zen"] = "Zen Browser",
        ["tor"] = "Tor Browser",
        ["whale"] = "Naver Whale",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Shell and system processes whose windows are never work (taskbar, start menu, search, lock screen).</summary>
    public static FrozenSet<string> ShellProcesses { get; } = new[]
    {
        "shellexperiencehost", "startmenuexperiencehost", "searchhost", "searchapp", "searchui", "lockapp",
        "textinputhost", "shellhost", "dwm", "csrss", "winlogon", "logonui", "sihost", "ctfmon",
        "screenclippinghost", "widgets", "widgetboard", "systemsettingsbroker", "peopleexperiencehost",
        "windowsinternal.composableshell.experiences.textinput.inputapp", "lockscreen", "credentialuibroker",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Window classes of the shell (taskbar, desktop, task switcher, menus, tooltips).</summary>
    public static FrozenSet<string> ShellWindowClasses { get; } = new[]
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow", "MultitaskingViewFrame",
        "ForegroundStaging", "TaskListThumbnailWnd", "#32768", "tooltips_class32", "SysShadow",
        "Windows.UI.Core.CoreWindow.Shell", "Shell_InputSwitchTopLevelWindow",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Titles of explorer.exe shell surfaces (English and Polish).</summary>
    public static FrozenSet<string> ShellTitles { get; } = new[]
    {
        "Program Manager", "Task Switching", "Przełączanie zadań", "Task View", "Widok zadań", "Start",
        "Search", "Wyszukaj", "Wyszukiwanie", "Action center", "Centrum akcji", "Notification Center",
        "Centrum powiadomień", "Quick settings", "Szybkie ustawienia", "System tray overflow window.",
        "Taskbar", "Pasek zadań",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Browser tab titles that carry no information (with no domain).</summary>
    public static FrozenSet<string> EmptyTabTitles { get; } = new[]
    {
        "New Tab", "Nowa karta", "New Private Tab", "Untitled", "Bez tytułu", "about:blank", "Start Page",
        "Strona startowa", "Speed Dial", "Szybkie wybieranie",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsBrowser(string process) => Browsers.ContainsKey(process);

    /// <summary>Lower-case, trimmed, without directory and ".exe".</summary>
    public static string NormalizeProcess(string? process)
    {
        if (string.IsNullOrWhiteSpace(process))
        {
            return "";
        }

        var name = process.Trim();
        var slash = name.LastIndexOfAny(['\\', '/']);
        if (slash >= 0)
        {
            name = name[(slash + 1)..];
        }

        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return name.Trim().ToLowerInvariant();
    }
}

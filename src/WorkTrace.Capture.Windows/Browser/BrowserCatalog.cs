namespace WorkTrace.Capture.Windows.Browser;

internal enum BrowserFamily
{
    Chromium = 1,
    Firefox = 2,
}

/// <summary>A supported browser: process name, window class and the brand suffixes its window titles carry.</summary>
internal sealed record BrowserInfo(string Process, BrowserFamily Family, string WindowClass, IReadOnlyList<string> Brands);

internal static class BrowserCatalog
{
    public const string ChromiumWindowClass = "Chrome_WidgetWin_1";
    public const string FirefoxWindowClass = "MozillaWindowClass";

    private static readonly Dictionary<string, BrowserInfo> ByProcess = new BrowserInfo[]
    {
        // Edge puts a zero-width space between "Microsoft" and "Edge" in its window titles.
        new("msedge", BrowserFamily.Chromium, ChromiumWindowClass, ["Microsoft​ Edge", "Microsoft Edge"]),
        new("chrome", BrowserFamily.Chromium, ChromiumWindowClass, ["Google Chrome"]),
        new("brave", BrowserFamily.Chromium, ChromiumWindowClass, ["Brave"]),
        new("vivaldi", BrowserFamily.Chromium, ChromiumWindowClass, ["Vivaldi"]),
        new("opera", BrowserFamily.Chromium, ChromiumWindowClass, ["Opera"]),
        new("firefox", BrowserFamily.Firefox, FirefoxWindowClass, ["Mozilla Firefox", "Firefox"]),
    }.ToDictionary(info => info.Process, StringComparer.Ordinal);

    public static bool IsBrowserWindowClass(string className) =>
        className is ChromiumWindowClass or FirefoxWindowClass;

    /// <summary>The browser for a lower-case process name whose top-level window has the given class.</summary>
    public static BrowserInfo? Find(string process, string windowClass) =>
        ByProcess.TryGetValue(process, out var info) && info.WindowClass == windowClass ? info : null;
}

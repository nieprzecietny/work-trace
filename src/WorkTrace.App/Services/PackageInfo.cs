using System.Runtime.InteropServices;

namespace WorkTrace.App.Services;

/// <summary>
/// Whether the process runs from an MSIX package (the Store build). Inside a package, writes to HKCU are
/// virtualized per app, so settings that change the user's registry (autostart Run value, PROMPT) would silently
/// do nothing; the UI shows manual steps instead.
/// </summary>
public interface IPackageInfo
{
    bool IsPackaged { get; }
}

/// <summary>kernel32 <c>GetCurrentPackageFullName</c>: succeeds only inside a package. Evaluated once.</summary>
public sealed class Kernel32PackageInfo : IPackageInfo
{
    private const int AppModelErrorNoPackage = 15700;

    private readonly Lazy<bool> _isPackaged = new(Detect);

    public bool IsPackaged => _isPackaged.Value;

    private static bool Detect()
    {
        try
        {
            var length = 0;
            return GetCurrentPackageFullName(ref length, null) != AppModelErrorNoPackage;
        }
        catch (EntryPointNotFoundException)
        {
            // Windows versions without the packaging API cannot run packaged.
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, char[]? packageFullName);
}

/// <summary>Texts and commands shown instead of the registry switches when running packaged.</summary>
public static class PackagedNotes
{
    /// <summary>Opens Windows Settings → Aplikacje → Autostart.</summary>
    public const string StartupAppsUri = "ms-settings:startupapps";

    public const string Autostart =
        "W wersji ze Sklepu Microsoft autostart włącza się w Ustawieniach systemu Windows → Aplikacje → Autostart.";

    public const string ConsoleTitle =
        "Wersja ze Sklepu Microsoft nie może zmieniać zmiennych środowiskowych użytkownika. Aby pokazywać katalog " +
        "w tytule konsoli, uruchom to polecenie samodzielnie w oknie cmd (dotyczy konsol otwartych później):";

    public const string DataDirectory =
        "Wersja ze Sklepu trzyma dane w prywatnym folderze pakietu; Windows usuwa je razem z aplikacją.";

    /// <summary>
    /// The <c>setx</c> line for cmd that turns the folder-in-title prompt on, keeping <paramref name="currentPrompt"/>
    /// when it can be quoted safely (no quote, no '%', no trailing backslash); otherwise the default prompt is used.
    /// cmd does not expand '$', so plain double quotes are enough.
    /// </summary>
    public static string SetxCommand(string? currentPrompt)
    {
        var keep = currentPrompt is not null && !currentPrompt.Contains('"') && !currentPrompt.Contains('%')
            && !currentPrompt.EndsWith('\\')
            ? currentPrompt
            : null;
        return $"setx PROMPT \"{CmdPrompt.Enable(keep)}\"";
    }
}

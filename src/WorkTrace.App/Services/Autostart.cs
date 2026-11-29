using Microsoft.Win32;

namespace WorkTrace.App.Services;

/// <summary>Starts WorkTrace at sign-in (per-user Run registry value).</summary>
public interface IAutostart
{
    bool IsEnabled { get; }

    void SetEnabled(bool enabled);
}

/// <summary>
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Run\WorkTrace. Registered in real mode only. Inside an MSIX package
/// the write would be virtualized and have no effect, so it does nothing there (the Store build's autostart is the
/// manifest's startup task, switched on by the user in Windows Settings).
/// </summary>
public sealed class RegistryAutostart(IPackageInfo package) : IAutostart
{
    // The classic installer's uninstaller removes this value too (packaging/installer/WorkTrace.iss).
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WorkTrace";

    public bool IsEnabled
    {
        get
        {
            if (package.IsPackaged)
            {
                return false;
            }

            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            return key?.GetValue(ValueName) is string;
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (package.IsPackaged)
        {
            return;
        }

        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled)
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Nie można ustalić ścieżki programu.");
            key.SetValue(ValueName, $"\"{exe}\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}

using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WorkTrace.App.Services;

/// <summary>
/// The <c>cmd</c> prompt that writes the current folder into the console title ("D:\work\acme&gt;"). A console tab
/// then says by itself where it works, which is the only reliable way to tell several tabs of one terminal apart.
/// The folder is followed by '&gt;', a character no path can contain, so the title parses without guessing even
/// while cmd appends " - command" to it.
/// </summary>
public static class CmdPrompt
{
    /// <summary>ESC ] 0 ; folder &gt; ESC \ : the "set window title" sequence, in PROMPT notation.</summary>
    public const string TitlePrefix = @"$E]0;$P$G$E\";

    /// <summary>What cmd shows when PROMPT is not set.</summary>
    public const string DefaultPrompt = "$P$G";

    public static bool IsEnabled(string? prompt) =>
        prompt is not null && prompt.Contains(TitlePrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The PROMPT value with the title sequence in front; an existing custom prompt is kept.</summary>
    public static string Enable(string? prompt) =>
        IsEnabled(prompt) ? prompt! : TitlePrefix + (string.IsNullOrEmpty(prompt) ? DefaultPrompt : prompt);

    /// <summary>
    /// The PROMPT value without the title sequence, or null when nothing but the default prompt is left
    /// (the variable is then removed).
    /// </summary>
    public static string? Disable(string? prompt)
    {
        if (string.IsNullOrEmpty(prompt))
        {
            return null;
        }

        var rest = prompt.Replace(TitlePrefix, "", StringComparison.OrdinalIgnoreCase);
        return rest.Length == 0 || rest.Equals(DefaultPrompt, StringComparison.OrdinalIgnoreCase) ? null : rest;
    }
}

/// <summary>Switches the folder-in-title prompt of <c>cmd</c> on and off for the current user.</summary>
public interface IConsoleTitleSetup
{
    bool IsEnabled { get; }

    void SetEnabled(bool enabled);
}

/// <summary>
/// The user environment variable PROMPT (HKCU\Environment). Applies to consoles opened afterwards. Registered in
/// real mode only. Inside an MSIX package the write would be virtualized and never reach cmd, so it does nothing
/// there; the settings page shows the <c>setx</c> command instead.
/// </summary>
public sealed class RegistryConsoleTitleSetup(IPackageInfo package) : IConsoleTitleSetup
{
    private const string EnvironmentKey = "Environment";
    private const string ValueName = "PROMPT";

    public bool IsEnabled => !package.IsPackaged && CmdPrompt.IsEnabled(Read());

    public void SetEnabled(bool enabled)
    {
        if (package.IsPackaged)
        {
            return;
        }

        using var key = Registry.CurrentUser.CreateSubKey(EnvironmentKey, writable: true);
        var current = key.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        var next = enabled ? CmdPrompt.Enable(current) : CmdPrompt.Disable(current);
        if (next is null)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        else if (!string.Equals(next, current, StringComparison.Ordinal))
        {
            key.SetValue(ValueName, next, RegistryValueKind.String);
        }

        // Tell running programs (Explorer, terminals) to re-read the environment for the consoles they start next.
        SendMessageTimeout(new nint(0xFFFF), 0x001A, 0, "Environment", 0x0002, 2000, out _);
    }

    private static string? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(EnvironmentKey, writable: false);
        return key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, string lParam, uint flags, uint timeout, out nint result);
}

/// <summary>Demo and tests: remembers the switch, never touches the registry.</summary>
public sealed class NoOpConsoleTitleSetup : IConsoleTitleSetup
{
    public bool IsEnabled { get; private set; }

    public void SetEnabled(bool enabled) => IsEnabled = enabled;
}

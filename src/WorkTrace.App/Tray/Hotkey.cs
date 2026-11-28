using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace WorkTrace.App.Tray;

/// <summary>Modifier flags as used by Win32 RegisterHotKey.</summary>
[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 0x1,
    Control = 0x2,
    Shift = 0x4,
    Win = 0x8,
}

/// <summary>A global hotkey: modifiers plus a Win32 virtual-key code.</summary>
public readonly record struct Hotkey(HotkeyModifiers Modifiers, int VirtualKey)
{
    private static readonly Dictionary<string, int> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20, ["Spacja"] = 0x20,
        ["Enter"] = 0x0D, ["Return"] = 0x0D,
        ["Tab"] = 0x09,
        ["Esc"] = 0x1B, ["Escape"] = 0x1B,
        ["Insert"] = 0x2D, ["Ins"] = 0x2D,
        ["Delete"] = 0x2E, ["Del"] = 0x2E,
        ["Home"] = 0x24, ["End"] = 0x23,
        ["PageUp"] = 0x21, ["PgUp"] = 0x21,
        ["PageDown"] = 0x22, ["PgDn"] = 0x22,
        ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28,
        ["Pause"] = 0x13,
        ["`"] = 0xC0, ["-"] = 0xBD, ["="] = 0xBB, [","] = 0xBC, ["."] = 0xBE, ["/"] = 0xBF, [";"] = 0xBA,
    };

    /// <summary>
    /// Parses "Ctrl+Alt+T", "Win+Shift+F9", "ctrl + alt + space". At least one modifier and exactly one key are
    /// required. Accepted modifiers: Ctrl/Control, Alt, Shift, Win. Keys: A–Z, 0–9, F1–F24, NumPad0–9 and named keys.
    /// </summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out Hotkey? hotkey)
    {
        hotkey = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var modifiers = HotkeyModifiers.None;
        int? key = null;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);

        // "Ctrl++" style: a trailing empty part means the key is '+'; not supported, reject.
        foreach (var part in parts)
        {
            if (part.Length == 0)
            {
                return false;
            }

            var modifier = part.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" or "CTL" => HotkeyModifiers.Control,
                "ALT" => HotkeyModifiers.Alt,
                "SHIFT" => HotkeyModifiers.Shift,
                "WIN" or "WINDOWS" or "META" => HotkeyModifiers.Win,
                _ => HotkeyModifiers.None,
            };
            if (modifier != HotkeyModifiers.None)
            {
                if (modifiers.HasFlag(modifier))
                {
                    return false;
                }

                modifiers |= modifier;
                continue;
            }

            if (key is not null || ParseKey(part) is not { } vk)
            {
                return false;
            }

            key = vk;
        }

        if (key is null || modifiers == HotkeyModifiers.None)
        {
            return false;
        }

        hotkey = new Hotkey(modifiers, key.Value);
        return true;
    }

    private static int? ParseKey(string part)
    {
        if (part.Length == 1)
        {
            var c = char.ToUpperInvariant(part[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                return c;
            }
        }

        if (part.Length >= 2 && (part[0] is 'F' or 'f')
            && int.TryParse(part.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var f) && f is >= 1 and <= 24)
        {
            return 0x70 + f - 1;
        }

        if (part.StartsWith("NumPad", StringComparison.OrdinalIgnoreCase) && part.Length == 7 && char.IsAsciiDigit(part[6]))
        {
            return 0x60 + (part[6] - '0');
        }

        return NamedKeys.TryGetValue(part, out var named) ? named : null;
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(HotkeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Win))
        {
            parts.Add("Win");
        }

        var vk = VirtualKey;
        parts.Add(vk switch
        {
            >= 'A' and <= 'Z' or >= '0' and <= '9' => ((char)vk).ToString(),
            >= 0x70 and <= 0x87 => "F" + (vk - 0x70 + 1).ToString(CultureInfo.InvariantCulture),
            >= 0x60 and <= 0x69 => "NumPad" + (vk - 0x60).ToString(CultureInfo.InvariantCulture),
            _ => NamedKeys.FirstOrDefault(kv => kv.Value == vk).Key ?? $"0x{vk:X2}",
        });
        return string.Join('+', parts);
    }
}

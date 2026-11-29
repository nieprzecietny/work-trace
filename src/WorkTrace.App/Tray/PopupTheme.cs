using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tray;

/// <summary>
/// Colours of the tray popups. Light and dark follow the system's app mode and use the dashboard's palette; high
/// contrast uses the system colours.
/// </summary>
internal sealed record PopupTheme(
    Color Card,
    Color Border,
    Color Text,
    Color Muted,
    Color Accent,
    Color Hover,
    Color Pressed,
    Color Line,
    Color Danger,
    bool HighContrast = false)
{
    public static PopupTheme Light { get; } = new(
        Card: Rgb(0xffffff),
        Border: Rgb(0xd0d7de),
        Text: Rgb(0x1f2328),
        Muted: Rgb(0x6a737d),
        Accent: Rgb(0x2b7de9),
        Hover: Rgb(0xf0f3f6),
        Pressed: Rgb(0xe3e8ed),
        Line: Rgb(0xe1e4e8),
        Danger: Rgb(0xc62828));

    public static PopupTheme Dark { get; } = new(
        Card: Rgb(0x24292f),
        Border: Rgb(0x4a525c),
        Text: Rgb(0xe6edf3),
        Muted: Rgb(0x9aa4af),
        Accent: Rgb(0x58a6ff),
        Hover: Rgb(0x30363d),
        Pressed: Rgb(0x3a424b),
        Line: Rgb(0x373e47),
        Danger: Rgb(0xff7b72));

    public static PopupTheme FromSystem()
    {
        if (WinForms.SystemInformation.HighContrast)
        {
            return new PopupTheme(
                Card: SystemColors.Window,
                Border: SystemColors.WindowText,
                Text: SystemColors.WindowText,
                Muted: SystemColors.WindowText,
                Accent: SystemColors.HotTrack,
                Hover: SystemColors.Highlight,
                Pressed: SystemColors.Highlight,
                Line: SystemColors.WindowText,
                Danger: SystemColors.WindowText,
                HighContrast: true);
        }

        return AppsUseLightTheme() ? Light : Dark;
    }

    /// <summary>Text colour on a row; in high contrast a hovered row is drawn in the selection colours.</summary>
    public Color On(Color normal, bool hot) => HighContrast && hot ? SystemColors.HighlightText : normal;

    /// <summary>"#rrggbb" as stored on a topic.</summary>
    public static bool TryParseHex(string? text, out Color color)
    {
        color = default;
        if (text is not { Length: 7 } || text[0] != '#'
            || !int.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
        {
            return false;
        }

        color = Rgb(rgb);
        return true;
    }

    private static Color Rgb(int rgb) => Color.FromArgb(0xff, (rgb >> 16) & 0xff, (rgb >> 8) & 0xff, rgb & 0xff);

    private static bool AppsUseLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }
}

/// <summary>
/// Theme, scale and fonts of one popup at one DPI. Sizes are given in pixels at 96 DPI and scaled here, because a
/// per-monitor aware process cannot rely on point sizes.
/// </summary>
internal sealed class PopupStyle : IDisposable
{
    public const WinForms.TextFormatFlags LineFlags = WinForms.TextFormatFlags.NoPrefix | WinForms.TextFormatFlags.SingleLine
        | WinForms.TextFormatFlags.EndEllipsis | WinForms.TextFormatFlags.NoPadding | WinForms.TextFormatFlags.VerticalCenter
        | WinForms.TextFormatFlags.Left;

    public const WinForms.TextFormatFlags CenterFlags = WinForms.TextFormatFlags.NoPrefix | WinForms.TextFormatFlags.SingleLine
        | WinForms.TextFormatFlags.NoPadding | WinForms.TextFormatFlags.VerticalCenter | WinForms.TextFormatFlags.HorizontalCenter;

    private const string Family = "Segoe UI";
    private const string SemiboldFamily = "Segoe UI Semibold";

    public PopupStyle(PopupTheme theme, float scale)
    {
        Theme = theme;
        Scale = scale > 0 ? scale : 1f;
        Small = Regular(12f);
        Body = Regular(13f);
        Item = Regular(14f);
        Title = Semibold(18f);
    }

    public PopupTheme Theme { get; }

    public float Scale { get; }

    /// <summary>Caption and the second line of a row.</summary>
    public Font Small { get; }

    /// <summary>Subtitle, buttons, messages.</summary>
    public Font Body { get; }

    /// <summary>First line of a row.</summary>
    public Font Item { get; }

    public Font Title { get; }

    public int Px(float value) => (int)MathF.Round(value * Scale);

    public int WidthOf(string text, Font font) =>
        WinForms.TextRenderer.MeasureText(text, font, Size.Empty,
            WinForms.TextFormatFlags.NoPrefix | WinForms.TextFormatFlags.SingleLine | WinForms.TextFormatFlags.NoPadding).Width;

    public void Dispose()
    {
        Small.Dispose();
        Body.Dispose();
        Item.Dispose();
        Title.Dispose();
    }

    private Font Regular(float pixels) => new(Family, pixels * Scale, FontStyle.Regular, GraphicsUnit.Pixel);

    private Font Semibold(float pixels)
    {
        var font = new Font(SemiboldFamily, pixels * Scale, FontStyle.Regular, GraphicsUnit.Pixel);
        if (string.Equals(font.Name, SemiboldFamily, StringComparison.OrdinalIgnoreCase))
        {
            return font;
        }

        // The semibold face is not installed: GDI+ substituted another family.
        font.Dispose();
        return new Font(Family, pixels * Scale, FontStyle.Bold, GraphicsUnit.Pixel);
    }
}

internal static class PopupShapes
{
    public static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }

        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal static class PopupNative
{
    public const int WsExTopmost = 0x00000008;
    public const int WsExToolWindow = 0x00000080;
    public const int WsExNoActivate = 0x08000000;
    public const int CsDropShadow = 0x00020000;

    /// <summary>Corner radius Windows 11 gives a rounded window, in pixels at 96 DPI.</summary>
    public const float CornerRadius = 8f;

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;

    /// <summary>Asks the compositor to round the window's corners. False where windows are not rounded.</summary>
    public static bool TryRoundCorners(nint window, Color border)
    {
        try
        {
            var round = DwmwcpRound;
            if (DwmSetWindowAttribute(window, DwmwaWindowCornerPreference, ref round, sizeof(int)) != 0)
            {
                return false;
            }

            // Where the compositor draws the outline of a rounded window itself, it matches the painted one.
            var colorRef = border.R | (border.G << 8) | (border.B << 16);
            _ = DwmSetWindowAttribute(window, DwmwaBorderColor, ref colorRef, sizeof(int));
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Scale of the screen relative to 96 DPI.</summary>
    public static float ScaleOf(WinForms.Screen? screen)
    {
        if (screen is null)
        {
            return 1f;
        }

        try
        {
            var bounds = screen.Bounds;
            var monitor = MonitorFromPoint(new Point(bounds.Left + (bounds.Width / 2), bounds.Top + (bounds.Height / 2)), 2);
            if (monitor != 0 && GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0 && dpiX > 0)
            {
                return dpiX / 96f;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Older Windows: one scale for all screens.
        }

        return 1f;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Point point, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);
}

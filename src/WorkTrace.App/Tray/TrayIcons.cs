using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using WorkTrace.App.Services;

namespace WorkTrace.App.Tray;

/// <summary>Small generated tray icons: a coloured disc per state, with a white dot while the manual timer runs.</summary>
internal static class TrayIcons
{
    public enum Kind
    {
        Active,
        Paused,
        Private,
        NotWired,
    }

    public static Kind KindOf(AppStatus? status) => status switch
    {
        null => Kind.NotWired,
        { IsPaused: true } => Kind.Paused,
        { PrivateMode: true } => Kind.Private,
        _ => Kind.Active,
    };

    public static Icon Create(Kind kind, bool timerRunning)
    {
        var color = kind switch
        {
            Kind.Active => Color.FromArgb(0x2b, 0x7d, 0xe9),
            Kind.Paused => Color.FromArgb(0x9a, 0x9a, 0x9a),
            Kind.Private => Color.FromArgb(0x7b, 0x4f, 0xc9),
            _ => Color.FromArgb(0xc8, 0x8a, 0x1e),
        };

        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var fill = new SolidBrush(color);
            g.FillEllipse(fill, 2, 2, 28, 28);
            if (kind == Kind.Paused)
            {
                using var bars = new SolidBrush(Color.White);
                g.FillRectangle(bars, 10, 9, 4, 14);
                g.FillRectangle(bars, 18, 9, 4, 14);
            }
            else if (timerRunning)
            {
                using var dot = new SolidBrush(Color.White);
                g.FillEllipse(dot, 10, 10, 12, 12);
                using var core = new SolidBrush(Color.FromArgb(0xd9, 0x3b, 0x3b));
                g.FillEllipse(core, 12, 12, 8, 8);
            }
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);
}

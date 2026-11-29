using System.Drawing;
using System.Runtime.InteropServices;
using WorkTrace.App.Services;
using WorkTrace.App.Tray;
using WorkTrace.Core.Model;
using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tests.Tray;

/// <summary>
/// Shows the card on the real desktop for a moment, on synthetic topics, to see what the compositor makes of it
/// (rounded corners, outline, shadow) and that it does not take focus. The picture is taken over a plain backdrop
/// window of our own, and is kept only when nothing else was inside the captured rectangle, so no pixel of the
/// user's desktop is read.
/// </summary>
[Trait("Category", "Live")]
public sealed class GapPromptLiveTests
{
    private const int Margin = 96;
    private const int Bleed = 16;
    private static readonly Color Backdrop = Color.FromArgb(0xc8, 0xd0, 0xd8);
    private static readonly DateTimeOffset T0 = new(2026, 11, 23, 11, 10, 0, TimeSpan.Zero);

    private static readonly Topic[] Topics =
    [
        new() { Id = 1, Name = "acme", Color = "#d9480f" },
        new() { Id = 2, ParentId = 1, Name = "Modernizacja sieci" },
        new() { Id = 3, ParentId = 2, Name = "Konfiguracja VPN (WTFIXTURE)" },
        new() { Id = 4, Name = "globex", Color = "#2f9e44" },
        new() { Id = 5, ParentId = 4, Name = "Sterownik pompy – płytka rev. C", Color = "#7048e8" },
        new() { Id = 6, Name = "Administracja" },
    ];

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void The_card_is_composed_with_round_corners_and_leaves_the_focus_alone(string themeName) => TrayRender.OnSta(() =>
    {
        // The application is per-monitor aware; the test host is not, so this thread opts in.
        var previousAwareness = SetThreadDpiAwarenessContext(-4);
        try
        {
            var theme = themeName == "dark" ? PopupTheme.Dark : PopupTheme.Light;
            var tree = new TopicTree(Topics);
            var choices = new[] { 3L, 5L, 6L }.Select(id => GapChoice.For(tree, Topics.Single(t => t.Id == id))).ToList();
            var foreground = GetForegroundWindow();

            using var popup = new GapPromptForm(new GapCandidate(T0, T0.AddMinutes(75)), choices, _ => Task.CompletedTask, () => { }, theme);
            var area = WinForms.Screen.PrimaryScreen!.WorkingArea;
            var corner = popup.Bounds;
            Assert.True(area.Contains(corner));
            Assert.InRange(area.Right - corner.Right, 8, 40);
            Assert.InRange(area.Bottom - corner.Bottom, 8, 40);

            // For the picture the card moves to the middle of the screen, over the backdrop.
            popup.Location = new Point(area.Left + ((area.Width - popup.Width) / 2), area.Top + ((area.Height - popup.Height) / 2));
            var frame = Rectangle.Inflate(popup.Bounds, Margin, Margin);
            Assert.True(area.Contains(Rectangle.Inflate(frame, Bleed, Bleed)));

            // The backdrop is larger than the captured frame, so its own edges and corners are never in the picture.
            using var backdrop = new BackdropForm { BackColor = Backdrop, Bounds = Rectangle.Inflate(frame, Bleed, Bleed) };
            backdrop.Show();
            popup.Show();
            Pump(1200);

            Assert.Equal(foreground, GetForegroundWindow());
            Assert.True(popup.Opacity > 0.9);

            Assert.True(OnlyOurWindows(frame, backdrop.Handle, popup.Handle), "Another window is inside the captured rectangle.");
            using var bitmap = new Bitmap(frame.Width, frame.Height);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.CopyFromScreen(frame.Location, Point.Empty, frame.Size);
            }

            var stillOurs = OnlyOurWindows(frame, backdrop.Handle, popup.Handle);
            // A point of the backdrop far from the card; the screen may shift colours slightly (colour management).
            var shown = bitmap.GetPixel(bitmap.Width / 2, 2);
            var foreign = RingMismatches(bitmap, shown);
            var geometry = $"frame {frame}, card {popup.Bounds}, dpi {popup.DeviceDpi}, windows {stillOurs}, backdrop shown as {shown.R:x2}{shown.G:x2}{shown.B:x2}, ring mismatches {foreign}";
            popup.Close();
            backdrop.Close();
            Assert.True(Near(shown, Backdrop, 12), "The backdrop is not where the picture was taken; the picture was discarded. " + geometry);
            Assert.True(stillOurs && foreign == 0, "Something else was drawn inside the captured rectangle; the picture was discarded. " + geometry);

            // The corner pixel belongs to the backdrop, not to the card: the compositor rounded the window.
            if (Environment.OSVersion.Version.Build >= 22000)
            {
                Assert.True(IsShadeOf(bitmap.GetPixel(Margin, Margin), Backdrop), "The corner of the card is not rounded.");
            }

            Assert.True(Near(bitmap.GetPixel(Margin + (popup.Width / 2), Margin + 6), theme.Card, 12), "The card is not drawn in its colour.");
            TrayRender.Save(bitmap, $"gap-prompt-live-{themeName}");
        }
        finally
        {
            SetThreadDpiAwarenessContext(previousAwareness);
        }
    });

    private static void Pump(int milliseconds)
    {
        var until = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < until)
        {
            WinForms.Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    /// <summary>Every sampled point of the rectangle belongs to one of the two fixture windows.</summary>
    private static bool OnlyOurWindows(Rectangle frame, nint backdrop, nint popup)
    {
        for (var y = frame.Top + 2; y < frame.Bottom; y += 6)
        {
            for (var x = frame.Left + 2; x < frame.Right; x += 6)
            {
                var root = GetAncestor(WindowFromPoint(new Point(x, y)), 2);
                if (root != backdrop && root != popup)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// How many of the outermost pixels are neither the plain backdrop nor the backdrop under the card's shadow
    /// (the same colour, darker).
    /// </summary>
    private static int RingMismatches(Bitmap bitmap, Color color)
    {
        var count = 0;
        for (var x = 0; x < bitmap.Width; x++)
        {
            count += IsShadeOf(bitmap.GetPixel(x, 0), color) ? 0 : 1;
            count += IsShadeOf(bitmap.GetPixel(x, bitmap.Height - 1), color) ? 0 : 1;
        }

        for (var y = 0; y < bitmap.Height; y++)
        {
            count += IsShadeOf(bitmap.GetPixel(0, y), color) ? 0 : 1;
            count += IsShadeOf(bitmap.GetPixel(bitmap.Width - 1, y), color) ? 0 : 1;
        }

        return count;
    }

    /// <summary>A black shadow over a colour scales its three channels by the same factor.</summary>
    private static bool IsShadeOf(Color pixel, Color color)
    {
        var factor = pixel.G / (double)color.G;
        return factor is >= 0.5 and <= 1.01
            && Math.Abs(pixel.R - (color.R * factor)) <= 3
            && Math.Abs(pixel.B - (color.B * factor)) <= 3;
    }

    private static bool Near(Color a, Color b, int tolerance) =>
        Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;

    private sealed class BackdropForm : WinForms.Form
    {
        public BackdropForm()
        {
            FormBorderStyle = WinForms.FormBorderStyle.None;
            StartPosition = WinForms.FormStartPosition.Manual;
            AutoScaleMode = WinForms.AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            Text = "WTFIXTURE backdrop";
        }

        protected override bool ShowWithoutActivation => true;

        protected override WinForms.CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000008 | 0x00000080 | 0x08000000;
                return cp;
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);
}

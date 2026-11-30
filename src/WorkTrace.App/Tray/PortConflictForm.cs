using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using WorkTrace.App.Hosting;
using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tray;

/// <summary>
/// Card shown in the corner of the screen at start when another program holds the saved dashboard port. It names
/// the program and offers two answers: close it and stay on the port, or use another port. Without an answer
/// within <see cref="AutoClose"/> the start goes on with another port, and the cross means the same, so the tracker
/// never waits for a user who is not there.
/// Like the gap card it never takes focus, ignores clicks in the first moment after it appears and does not time
/// out under the pointer.
/// </summary>
internal sealed class PortConflictForm : WinForms.Form
{
    public static readonly TimeSpan AutoClose = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ClickGrace = TimeSpan.FromMilliseconds(400);

    internal const string CloseContext = "Port zostaje. Program może stracić niezapisane dane.";
    internal const string OtherText = "Użyj innego portu";
    internal const string OtherContext = "Adres panelu i asystenta (MCP) się zmieni.";

    private const float CardWidth = 372f;
    private const int TickMs = 200;
    private const int FadeMs = 15;
    private const double FadeStep = 0.14;

    // Just under 1: at exactly 1 WinForms drops the layered style, which flashes the window once.
    private const double Opaque = 0.995;

    private readonly PopupTheme _theme;
    private readonly ChoiceRow _closeRow;
    private readonly ChoiceRow _otherRow;
    private readonly CloseButton _close;
    private readonly WinForms.Timer _timer = new() { Interval = TickMs };
    private readonly WinForms.Timer _fade = new() { Interval = FadeMs };
    private PopupStyle _style;
    private Rectangle _markRect;
    private Rectangle _captionRect;
    private Rectangle _titleRect;
    private Rectangle _subtitleRect;
    private Rectangle _countdownRect;
    private int _lineY;
    private bool _rounded;
    private long _remainingMs = (long)AutoClose.TotalMilliseconds;
    private long _lastTick;
    private long? _shownAt;

    /// <param name="conflict">A conflict with a holder.</param>
    /// <param name="theme">Defaults to the system's app mode.</param>
    /// <param name="scale">Relative to 96 DPI; defaults to the primary screen's.</param>
    public PortConflictForm(PortConflict conflict, PopupTheme? theme = null, float? scale = null)
    {
        Conflict = conflict;
        var holder = conflict.Holder ?? throw new ArgumentException("The conflict names no holder.", nameof(conflict));
        _theme = theme ?? PopupTheme.FromSystem();
        _style = new PopupStyle(_theme, scale ?? PopupNative.ScaleOf(WinForms.Screen.PrimaryScreen));

        Text = "WorkTrace";
        AccessibleName = "WorkTrace";
        AccessibleDescription = $"{Title(conflict)}. {Subtitle(holder)}";
        FormBorderStyle = WinForms.FormBorderStyle.None;
        StartPosition = WinForms.FormStartPosition.Manual;
        AutoScaleMode = WinForms.AutoScaleMode.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = _theme.Card;

        _closeRow = new ChoiceRow(_style, CloseText(holder), CloseContext, _theme.Danger);
        _closeRow.Click += (_, _) => Choose(PortChoice.CloseProgram);
        Controls.Add(_closeRow);

        _otherRow = new ChoiceRow(_style, OtherText, OtherContext, _theme.Accent);
        _otherRow.Click += (_, _) => Choose(PortChoice.UseAnotherPort);
        Controls.Add(_otherRow);

        _close = new CloseButton(_style, OtherText);
        _close.Click += (_, _) => Close();
        Controls.Add(_close);

        Arrange();

        _timer.Tick += (_, _) => OnTick();
        _fade.Tick += (_, _) => OnFade();
    }

    public PortConflict Conflict { get; }

    /// <summary>The answer; another port until the user says otherwise.</summary>
    public PortChoice Choice { get; private set; } = PortChoice.UseAnotherPort;

    internal ChoiceRow CloseRow => _closeRow;

    internal ChoiceRow OtherRow => _otherRow;

    internal CloseButton CloseBox => _close;

    /// <summary>Milliseconds, monotonic.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<long> Ticks { get; set; } = () => Environment.TickCount64;

    internal TimeSpan Remaining => TimeSpan.FromMilliseconds(Math.Max(0, _remainingMs));

    protected override bool ShowWithoutActivation => true;

    protected override WinForms.CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= PopupNative.WsExTopmost | PopupNative.WsExToolWindow | PopupNative.WsExNoActivate;
            cp.ClassStyle |= PopupNative.CsDropShadow;
            return cp;
        }
    }

    internal static string Title(PortConflict conflict) => $"Port {conflict.Port} jest zajęty";

    internal static string Subtitle(PortHolder holder) => $"Trzyma go program {holder.Name} (PID {holder.ProcessId}).";

    internal static string CloseText(PortHolder holder) => $"Zamknij {holder.Name}";

    internal static string Countdown(TimeSpan remaining) => $"Bez odpowiedzi: inny port za {(int)Math.Ceiling(remaining.TotalSeconds)} s";

    /// <summary>
    /// Shows the card on a thread of its own with its own message loop, because the question comes before the
    /// tray's thread exists. When no window can be shown the answer is another port: the start must go on.
    /// </summary>
    public static Task<PortChoice> AskAsync(PortConflict conflict, CancellationToken ct) => AskAsync(conflict, ct, shown: null);

    /// <param name="shown">Runs on the card's thread once the card is on the screen.</param>
    internal static Task<PortChoice> AskAsync(PortConflict conflict, CancellationToken ct, Action<PortConflictForm>? shown)
    {
        var answer = new TaskCompletionSource<PortChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                WinFormsSetup.EnsureInitialized();
                using var form = new PortConflictForm(conflict);
                if (shown is not null)
                {
                    form.Shown += (_, _) => shown(form);
                }

                using var cancel = ct.Register(() => CloseFromAnotherThread(form));
                WinForms.Application.Run(form);
                answer.TrySetResult(form.Choice);
            }
            catch (Exception)
            {
                answer.TrySetResult(PortChoice.UseAnotherPort);
            }
        })
        {
            IsBackground = true,
            Name = "worktrace-port-question",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return answer.Task;
    }

    /// <summary>Starts the click grace period and the timeout. Called when the window appears.</summary>
    internal void Arm()
    {
        _shownAt = Ticks();
        _lastTick = _shownAt.Value;
    }

    /// <summary>One timer step: the timeout runs only while the pointer is elsewhere.</summary>
    internal void Advance(bool pointerOver)
    {
        var now = Ticks();
        var elapsed = Math.Max(0, now - _lastTick);
        _lastTick = now;
        if (pointerOver)
        {
            return;
        }

        _remainingMs -= elapsed;
        if (_remainingMs <= 0)
        {
            Close();
            return;
        }

        Invalidate(new Rectangle(0, _lineY, ClientSize.Width, ClientSize.Height - _lineY));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _rounded = PopupNative.TryRoundCorners(Handle, _theme.Border);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (WinForms.SystemInformation.IsMenuFadeEnabled && !WinForms.SystemInformation.TerminalServerSession)
        {
            Opacity = 0;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Arm();
        _timer.Start();
        if (Opacity < Opaque)
        {
            _fade.Start();
        }
    }

    protected override void OnDpiChanged(WinForms.DpiChangedEventArgs e)
    {
        // The card sizes and places itself; the default handling would stretch it instead.
        e.Cancel = true;
        base.OnDpiChanged(e);

        var old = _style;
        _style = new PopupStyle(_theme, e.DeviceDpiNew / 96f);
        foreach (var button in Controls.OfType<PopupButton>())
        {
            button.Style = _style;
        }

        old.Dispose();
        Arrange();
        Invalidate(true);
    }

    protected override void OnPaint(WinForms.PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = _style;
        g.Clear(_theme.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using (var mark = new SolidBrush(_theme.Accent))
        {
            g.FillEllipse(mark, _markRect);
        }

        WinForms.TextRenderer.DrawText(g, Text, s.Small, _captionRect, _theme.Muted, PopupStyle.LineFlags);
        WinForms.TextRenderer.DrawText(g, Title(Conflict), s.Title, _titleRect, _theme.Text, PopupStyle.LineFlags);
        WinForms.TextRenderer.DrawText(g, Subtitle(Conflict.Holder!), s.Body, _subtitleRect, _theme.Muted, PopupStyle.LineFlags);

        using (var line = new Pen(_theme.Line, Math.Max(1f, MathF.Round(s.Scale))))
        {
            g.DrawLine(line, s.Px(16), _lineY + 0.5f, ClientSize.Width - s.Px(16), _lineY + 0.5f);
        }

        WinForms.TextRenderer.DrawText(g, Countdown(Remaining), s.Small, _countdownRect, _theme.Muted, PopupStyle.LineFlags);

        using var outline = _rounded
            ? PopupShapes.RoundedRect(new RectangleF(0.5f, 0.5f, ClientSize.Width - 1, ClientSize.Height - 1), (PopupNative.CornerRadius * s.Scale) - 0.5f)
            : PopupShapes.RoundedRect(new RectangleF(0.5f, 0.5f, ClientSize.Width - 1, ClientSize.Height - 1), 0);

        // Time left before the start goes on by itself: a thin line along the bottom edge, inside the outline.
        var fraction = (float)Math.Clamp(_remainingMs / AutoClose.TotalMilliseconds, 0, 1);
        if (fraction > 0)
        {
            var height = Math.Max(2, s.Px(2));
            var state = g.Save();
            g.SetClip(outline);
            using var bar = new SolidBrush(Color.FromArgb(_theme.HighContrast ? 255 : 120, _theme.Accent));
            g.FillRectangle(bar, 0, ClientSize.Height - height - 1, ClientSize.Width * fraction, height);
            g.Restore(state);
        }

        using var border = new Pen(_theme.Border);
        g.DrawPath(border, outline);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _fade.Dispose();
            _style.Dispose();
        }

        base.Dispose(disposing);
    }

    private static void CloseFromAnotherThread(PortConflictForm form)
    {
        try
        {
            if (form.IsHandleCreated && !form.IsDisposed)
            {
                form.BeginInvoke(form.Close);
            }
        }
        catch (InvalidOperationException)
        {
            // The window is closing already.
        }
    }

    /// <summary>Lays the card out for the current scale and anchors it to the corner of the primary work area.</summary>
    private void Arrange()
    {
        var s = _style;
        var width = s.Px(CardWidth);
        var side = s.Px(16);

        var box = s.Px(26);
        _close.Bounds = new Rectangle(width - s.Px(8) - box, s.Px(8), box, box);
        _markRect = new Rectangle(side, s.Px(16), s.Px(10), s.Px(10));
        _captionRect = new Rectangle(side + s.Px(17), s.Px(11), _close.Left - side - s.Px(21), s.Px(20));

        var y = s.Px(38);
        _titleRect = new Rectangle(side, y, width - (2 * side), s.Title.Height);
        y = _titleRect.Bottom + s.Px(1);
        _subtitleRect = new Rectangle(side, y, width - (2 * side), s.Body.Height);
        y = _subtitleRect.Bottom + s.Px(10);

        foreach (var row in new[] { _closeRow, _otherRow })
        {
            row.Bounds = new Rectangle(s.Px(6), y, width - s.Px(12), s.Px(row.PreferredHeight));
            y = row.Bottom + s.Px(2);
        }

        y += s.Px(5);
        _lineY = y;
        y += s.Px(7);

        _countdownRect = new Rectangle(side, y, width - (2 * side), s.Small.Height + s.Px(4));
        y = _countdownRect.Bottom + s.Px(9);

        ClientSize = new Size(width, y);
        var area = WinForms.Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        var margin = s.Px(12);
        Location = new Point(area.Right - width - margin, area.Bottom - y - margin);
    }

    private bool InGrace() => _shownAt is { } shown && Ticks() - shown < (long)ClickGrace.TotalMilliseconds;

    private void OnTick() => Advance(Bounds.Contains(WinForms.Cursor.Position));

    private void OnFade()
    {
        var next = Opacity + FadeStep;
        if (next >= Opaque)
        {
            Opacity = Opaque;
            _fade.Stop();
        }
        else
        {
            Opacity = next;
        }
    }

    private void Choose(PortChoice choice)
    {
        if (InGrace())
        {
            return;
        }

        Choice = choice;
        Close();
    }
}

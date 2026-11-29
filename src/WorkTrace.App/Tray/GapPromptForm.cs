using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tray;

/// <summary>
/// Card shown in the corner of the screen on return after an away period: how long, from when to when, then one
/// row per recent topic and "Przerwa"; one click books the whole period. "Inny temat…" opens the gaps page,
/// "Później", the cross and the timeout just close it; the gaps page lists the period later.
/// It never takes focus (the user is about to type into whatever they came back to), ignores clicks in the first
/// moment after it appears (a click aimed at the window underneath), and does not time out under the pointer.
/// </summary>
internal sealed class GapPromptForm : WinForms.Form
{
    public static readonly TimeSpan AutoClose = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan ClickGrace = TimeSpan.FromMilliseconds(400);
    public const int MaxTopics = 4;

    internal const string BreakText = "Przerwa";
    internal const string OtherText = "Inny temat…";
    internal const string PickText = "Wybierz temat…";
    internal const string LaterText = "Później";
    internal const string SaveFailedText = "Nie udało się zapisać wpisu.";

    private const float CardWidth = 372f;
    private const int TickMs = 200;
    private const int FadeMs = 15;
    private const double FadeStep = 0.14;

    // Just under 1: at exactly 1 WinForms drops the layered style, which flashes the window once.
    private const double Opaque = 0.995;

    private readonly PopupTheme _theme;
    private readonly Func<long?, Task> _choose;
    private readonly List<ChoiceRow> _rows = [];
    private readonly TextButton? _other;
    private readonly TextButton _later;
    private readonly CloseButton _close;
    private readonly WinForms.Timer _timer = new() { Interval = TickMs };
    private readonly WinForms.Timer _fade = new() { Interval = FadeMs };
    private PopupStyle _style;
    private Rectangle _markRect;
    private Rectangle _captionRect;
    private Rectangle _titleRect;
    private Rectangle _subtitleRect;
    private Rectangle _errorRect;
    private int _lineY;
    private string? _error;
    private bool _busy;
    private bool _rounded;
    private long _remainingMs = (long)AutoClose.TotalMilliseconds;
    private long _lastTick;
    private long? _shownAt;

    /// <param name="choose">Books the period: a topic id, or null for a break.</param>
    /// <param name="openGaps">Opens the gaps page; without it "Inny temat…" is not offered.</param>
    /// <param name="theme">Defaults to the system's app mode.</param>
    /// <param name="scale">Relative to 96 DPI; defaults to the primary screen's.</param>
    public GapPromptForm(
        GapCandidate gap,
        IReadOnlyList<GapChoice> choices,
        Func<long?, Task> choose,
        Action? openGaps = null,
        PopupTheme? theme = null,
        float? scale = null)
    {
        Gap = gap;
        _choose = choose;
        _theme = theme ?? PopupTheme.FromSystem();
        _style = new PopupStyle(_theme, scale ?? PopupNative.ScaleOf(WinForms.Screen.PrimaryScreen));

        Text = "WorkTrace";
        AccessibleName = "WorkTrace";
        AccessibleDescription = GapPrompts.Question(gap);
        FormBorderStyle = WinForms.FormBorderStyle.None;
        StartPosition = WinForms.FormStartPosition.Manual;
        AutoScaleMode = WinForms.AutoScaleMode.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = _theme.Card;

        foreach (var choice in choices.Take(MaxTopics))
        {
            var id = choice.TopicId;
            AddRow(new ChoiceRow(_style, choice.Name, choice.Context, choice.Color ?? _theme.Accent), () => ChooseAsync(id));
        }

        AddRow(new ChoiceRow(_style, BreakText, null, marker: null), () => ChooseAsync(null));

        if (openGaps is not null)
        {
            _other = new TextButton(_style, _rows.Count > 1 ? OtherText : PickText, accent: true);
            _other.Click += (_, _) =>
            {
                if (!InGrace())
                {
                    openGaps();
                    Close();
                }
            };
            Controls.Add(_other);
        }

        _later = new TextButton(_style, LaterText, accent: false);
        _later.Click += (_, _) => Close();
        Controls.Add(_later);

        _close = new CloseButton(_style, LaterText);
        _close.Click += (_, _) => Close();
        Controls.Add(_close);

        Arrange();

        _timer.Tick += (_, _) => OnTick();
        _fade.Tick += (_, _) => OnFade();
    }

    public GapCandidate Gap { get; }

    internal IReadOnlyList<ChoiceRow> Rows => _rows;

    internal TextButton? OtherButton => _other;

    internal TextButton LaterButton => _later;

    internal CloseButton CloseBox => _close;

    internal string? Error => _error;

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

    /// <summary>Starts the click grace period and the timeout. Called when the window appears.</summary>
    internal void Arm()
    {
        _shownAt = Ticks();
        _lastTick = _shownAt.Value;
    }

    /// <summary>One timer step: the timeout runs only while the pointer is elsewhere and nothing is being saved.</summary>
    internal void Advance(bool pointerOver)
    {
        var now = Ticks();
        var elapsed = Math.Max(0, now - _lastTick);
        _lastTick = now;
        if (pointerOver || _busy)
        {
            return;
        }

        _remainingMs -= elapsed;
        if (_remainingMs <= 0)
        {
            Close();
            return;
        }

        var strip = _style.Px(4);
        Invalidate(new Rectangle(0, ClientSize.Height - strip, ClientSize.Width, strip));
    }

    internal void ShowError(string message)
    {
        _error = message;
        Arrange();
        Invalidate();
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
        WinForms.TextRenderer.DrawText(g, GapPrompts.Title(Gap), s.Title, _titleRect, _theme.Text, PopupStyle.LineFlags);
        WinForms.TextRenderer.DrawText(g, GapPrompts.Subtitle(Gap), s.Body, _subtitleRect, _theme.Muted, PopupStyle.LineFlags);

        using (var line = new Pen(_theme.Line, Math.Max(1f, MathF.Round(s.Scale))))
        {
            g.DrawLine(line, s.Px(16), _lineY + 0.5f, ClientSize.Width - s.Px(16), _lineY + 0.5f);
        }

        if (_error is not null)
        {
            WinForms.TextRenderer.DrawText(g, _error, s.Body, _errorRect, _theme.Danger, PopupStyle.LineFlags);
        }

        using var outline = _rounded
            ? PopupShapes.RoundedRect(new RectangleF(0.5f, 0.5f, ClientSize.Width - 1, ClientSize.Height - 1), (PopupNative.CornerRadius * s.Scale) - 0.5f)
            : PopupShapes.RoundedRect(new RectangleF(0.5f, 0.5f, ClientSize.Width - 1, ClientSize.Height - 1), 0);

        // Time left before the card closes itself: a thin line along the bottom edge, inside the outline.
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

    private void AddRow(ChoiceRow row, Func<Task> click)
    {
        row.Click += async (_, _) => await click();
        _rows.Add(row);
        Controls.Add(row);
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

        foreach (var row in _rows)
        {
            row.Bounds = new Rectangle(s.Px(6), y, width - s.Px(12), s.Px(row.PreferredHeight));
            y = row.Bottom + s.Px(2);
        }

        y += s.Px(5);
        _lineY = y;
        y += s.Px(7);

        if (_error is not null)
        {
            _errorRect = new Rectangle(side, y, width - (2 * side), s.Body.Height + s.Px(4));
            y = _errorRect.Bottom + s.Px(3);
        }
        else
        {
            _errorRect = Rectangle.Empty;
        }

        var buttonHeight = s.Px(TextButton.Height96);
        if (_other is not null)
        {
            _other.Bounds = new Rectangle(s.Px(6), y, _other.PreferredWidth, buttonHeight);
        }

        var laterWidth = _later.PreferredWidth;
        _later.Bounds = new Rectangle(width - s.Px(6) - laterWidth, y, laterWidth, buttonHeight);
        y += buttonHeight + s.Px(9);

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

    private async Task ChooseAsync(long? topicId)
    {
        if (_busy || InGrace())
        {
            return;
        }

        _busy = true;
        try
        {
            await _choose(topicId);
            Close();
        }
        catch (Exception)
        {
            // Nothing was booked; the period stays on the gaps page. The card stays open for another try,
            // unless it was closed while the entry was being saved.
            if (!IsDisposed)
            {
                ShowError(SaveFailedText);
            }
        }
        finally
        {
            _busy = false;
        }
    }
}

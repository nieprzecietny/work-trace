using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tray;

/// <summary>
/// Base of the popup's clickable parts: owner-drawn, never focusable (the popup does not take focus), with a hover
/// and a pressed state.
/// </summary>
internal abstract class PopupButton : WinForms.Control
{
    private PopupStyle _style;
    private bool _hot;
    private bool _down;

    protected PopupButton(PopupStyle style)
    {
        _style = style;
        SetStyle(
            WinForms.ControlStyles.UserPaint | WinForms.ControlStyles.AllPaintingInWmPaint
            | WinForms.ControlStyles.OptimizedDoubleBuffer | WinForms.ControlStyles.ResizeRedraw,
            true);
        SetStyle(WinForms.ControlStyles.Selectable, false);
        TabStop = false;
        AccessibleRole = WinForms.AccessibleRole.PushButton;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public PopupStyle Style
    {
        get => _style;
        set
        {
            _style = value;
            Invalidate();
        }
    }

    /// <summary>The pointer is over the control.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Hot
    {
        get => _hot;
        set
        {
            if (_hot != value)
            {
                _hot = value;
                Invalidate();
            }
        }
    }

    protected bool Down => _down;

    internal void PerformClick() => OnClick(EventArgs.Empty);

    protected override void OnMouseEnter(EventArgs e)
    {
        Hot = true;
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _down = false;
        Hot = false;
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(WinForms.MouseEventArgs e)
    {
        if (e.Button == WinForms.MouseButtons.Left)
        {
            _down = true;
            Invalidate();
        }

        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(WinForms.MouseEventArgs e)
    {
        _down = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    /// <summary>The card colour, with the rounded highlight while the pointer is over the control.</summary>
    protected void PaintSurface(Graphics g, float radius)
    {
        var theme = _style.Theme;
        g.Clear(theme.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (!_hot)
        {
            return;
        }

        using var brush = new SolidBrush(_down ? theme.Pressed : theme.Hover);
        using var path = PopupShapes.RoundedRect(new RectangleF(0, 0, Width, Height), radius * _style.Scale);
        g.FillPath(brush, path);
    }
}

/// <summary>One answer: a marker, a name and an optional second line.</summary>
internal sealed class ChoiceRow : PopupButton
{
    public const float TwoLineHeight = 46f;
    public const float OneLineHeight = 36f;

    private readonly string _name;
    private readonly string? _context;
    private readonly Color? _marker;

    /// <param name="marker">Colour of the filled marker; null draws the hollow "no topic" ring.</param>
    public ChoiceRow(PopupStyle style, string name, string? context, Color? marker)
        : base(style)
    {
        _name = name;
        _context = string.IsNullOrWhiteSpace(context) ? null : context;
        _marker = marker;
        AccessibleName = _context is null ? name : $"{name}, {_context}";
    }

    public float PreferredHeight => _context is null ? OneLineHeight : TwoLineHeight;

    protected override void OnPaint(WinForms.PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = Style;
        PaintSurface(g, 6f);

        var size = s.Px(10);
        var marker = new RectangleF(s.Px(10), (Height - size) / 2f, size, size);
        if (_marker is { } color)
        {
            using var brush = new SolidBrush(s.Theme.HighContrast ? s.Theme.On(s.Theme.Text, Hot) : color);
            g.FillEllipse(brush, marker);
        }
        else
        {
            using var pen = new Pen(s.Theme.On(s.Theme.Muted, Hot), Math.Max(1f, 1.5f * s.Scale));
            marker.Inflate(-pen.Width / 2f, -pen.Width / 2f);
            g.DrawEllipse(pen, marker);
        }

        var left = s.Px(30);
        var width = Width - left - s.Px(12);
        if (_context is null)
        {
            WinForms.TextRenderer.DrawText(g, _name, s.Item, new Rectangle(left, 0, width, Height), s.Theme.On(s.Theme.Text, Hot), PopupStyle.LineFlags);
            return;
        }

        var nameHeight = s.Item.Height;
        var contextHeight = s.Small.Height;
        var top = (Height - nameHeight - contextHeight) / 2;
        WinForms.TextRenderer.DrawText(g, _name, s.Item, new Rectangle(left, top, width, nameHeight), s.Theme.On(s.Theme.Text, Hot), PopupStyle.LineFlags);
        WinForms.TextRenderer.DrawText(g, _context, s.Small, new Rectangle(left, top + nameHeight, width, contextHeight), s.Theme.On(s.Theme.Muted, Hot), PopupStyle.LineFlags);
    }
}

/// <summary>A text-only button; the accent variant reads as a link.</summary>
internal sealed class TextButton : PopupButton
{
    public const float Height96 = 28f;

    private readonly bool _accent;

    public TextButton(PopupStyle style, string text, bool accent)
        : base(style)
    {
        Text = text;
        AccessibleName = text;
        _accent = accent;
    }

    public int PreferredWidth => Style.WidthOf(Text, Style.Body) + Style.Px(20);

    protected override void OnPaint(WinForms.PaintEventArgs e)
    {
        var s = Style;
        PaintSurface(e.Graphics, 5f);
        var color = _accent ? s.Theme.Accent : Hot ? s.Theme.Text : s.Theme.Muted;
        WinForms.TextRenderer.DrawText(e.Graphics, Text, s.Body, ClientRectangle, s.Theme.On(color, Hot), PopupStyle.CenterFlags);
    }
}

/// <summary>The cross in the corner.</summary>
internal sealed class CloseButton : PopupButton
{
    public CloseButton(PopupStyle style, string name)
        : base(style)
    {
        AccessibleName = name;
    }

    protected override void OnPaint(WinForms.PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = Style;
        PaintSurface(g, 5f);

        var arm = 4.5f * s.Scale;
        var cx = Width / 2f;
        var cy = Height / 2f;
        using var pen = new Pen(s.Theme.On(Hot ? s.Theme.Text : s.Theme.Muted, Hot), Math.Max(1f, 1.25f * s.Scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        g.DrawLine(pen, cx - arm, cy - arm, cx + arm, cy + arm);
        g.DrawLine(pen, cx - arm, cy + arm, cx + arm, cy - arm);
    }
}

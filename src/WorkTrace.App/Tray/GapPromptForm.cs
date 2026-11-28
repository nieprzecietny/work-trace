using System.Drawing;
using WorkTrace.App.Services;
using WorkTrace.Core.Model;
using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tray;

/// <summary>
/// Small always-on-top window shown on return after an away period. It never takes focus (the user is about to
/// type into whatever they came back to): "Nie było Cię 1 h 15 min — co robiłeś?" with up to four recent topics,
/// "Przerwa" and "Później". "Później" and the two-minute timeout just close it; the Luki page lists the gap later.
/// </summary>
internal sealed class GapPromptForm : WinForms.Form
{
    public static readonly TimeSpan AutoClose = TimeSpan.FromMinutes(2);
    public const int MaxTopics = 4;

    private const int WsExTopmost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private readonly WinForms.Timer _timeout = new();
    private readonly WinForms.Label _error = new() { AutoSize = true, ForeColor = Color.Firebrick, MaximumSize = new Size(360, 0) };
    private readonly Func<long?, Task> _choose;
    private bool _busy;

    public GapPromptForm(GapCandidate gap, IReadOnlyList<(Topic Topic, string Path)> topics, Func<long?, Task> choose)
    {
        _choose = choose;
        Gap = gap;
        Text = "WorkTrace";
        TopMost = true;
        ShowInTaskbar = false;
        FormBorderStyle = WinForms.FormBorderStyle.FixedToolWindow;
        ControlBox = false;
        StartPosition = WinForms.FormStartPosition.Manual;
        AutoScaleMode = WinForms.AutoScaleMode.Font;
        AutoSize = true;
        AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink;
        Padding = new WinForms.Padding(10);
        Font = new Font("Segoe UI", 9f);

        var layout = new WinForms.FlowLayoutPanel
        {
            FlowDirection = WinForms.FlowDirection.TopDown,
            AutoSize = true,
            AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Dock = WinForms.DockStyle.Fill,
        };

        var question = new WinForms.Label
        {
            Text = GapPrompts.Question(gap),
            AutoSize = true,
            MaximumSize = new Size(360, 0),
            Font = new Font(Font, FontStyle.Bold),
            Margin = new WinForms.Padding(0, 0, 0, 2),
        };
        var range = new WinForms.Label
        {
            Text = $"{Fmt.Time(gap.StartUtc)}–{Fmt.Time(gap.EndUtc)}",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new WinForms.Padding(0, 0, 0, 6),
        };
        layout.Controls.Add(question);
        layout.Controls.Add(range);

        foreach (var (topic, path) in topics.Take(MaxTopics))
        {
            var id = topic.Id;
            layout.Controls.Add(Button(path, () => ChooseAsync(id)));
        }

        var row = new WinForms.FlowLayoutPanel { AutoSize = true, FlowDirection = WinForms.FlowDirection.LeftToRight, Margin = new WinForms.Padding(0, 4, 0, 0) };
        row.Controls.Add(Button("Przerwa", () => ChooseAsync(null), width: 120));
        row.Controls.Add(Button("Później", () =>
        {
            Close();
            return Task.CompletedTask;
        }, width: 120));
        layout.Controls.Add(row);
        layout.Controls.Add(_error);
        Controls.Add(layout);

        _timeout.Interval = (int)AutoClose.TotalMilliseconds;
        _timeout.Tick += (_, _) => Close();
    }

    public GapCandidate Gap { get; }

    protected override bool ShowWithoutActivation => true;

    protected override WinForms.CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExTopmost | WsExToolWindow | WsExNoActivate;
            return cp;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var area = WinForms.Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        Location = new Point(area.Right - Width - 16, area.Bottom - Height - 16);
        _timeout.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timeout.Dispose();
        }

        base.Dispose(disposing);
    }

    private WinForms.Button Button(string text, Func<Task> click, int width = 360)
    {
        var button = new WinForms.Button
        {
            Text = text.Replace("&", "&&", StringComparison.Ordinal),
            Width = width,
            Height = 28,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new WinForms.Padding(0, 2, 6, 2),
            TabStop = false,
        };
        button.Click += async (_, _) => await click();
        return button;
    }

    private async Task ChooseAsync(long? topicId)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        try
        {
            await _choose(topicId);
            Close();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            _error.Text = "Nie udało się zapisać wpisu.";
        }
        finally
        {
            _busy = false;
        }
    }
}

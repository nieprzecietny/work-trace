using System.Drawing;
using WorkTrace.App.Services;
using WorkTrace.Core.Model;
using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tray;

/// <summary>
/// Always-on-top manual-timer quick pick, usable with the keyboard alone: type to filter, Up/Down to choose,
/// Enter starts, Ctrl+Enter stops the running timer, Esc closes. Recent topics come first (marked ★).
/// </summary>
internal sealed class QuickPickForm : WinForms.Form
{
    private readonly IAppControl _control;
    private readonly List<QuickPickItem> _items;
    private readonly WinForms.TextBox _filter = new() { PlaceholderText = "Szukaj tematu…" };
    private readonly WinForms.ListBox _list = new() { IntegralHeight = false, Height = 220 };
    private readonly WinForms.ComboBox _activity = new() { DropDownStyle = WinForms.ComboBoxStyle.DropDown };
    private readonly WinForms.TextBox _note = new() { PlaceholderText = "Notatka (opcjonalnie)" };
    private readonly WinForms.Button _start = new() { Text = "&Start", AutoSize = true };
    private readonly WinForms.Button _stop = new() { Text = "&Zatrzymaj stoper", AutoSize = true };
    private readonly WinForms.Button _cancel = new() { Text = "Anuluj", AutoSize = true };
    private readonly WinForms.Label _status = new() { AutoSize = true, MaximumSize = new Size(440, 0) };
    private readonly WinForms.Label _error = new() { AutoSize = true, ForeColor = Color.Firebrick, MaximumSize = new Size(440, 0) };

    public QuickPickForm(IAppControl control, IReadOnlyList<QuickPickItem> items, IReadOnlyList<string> activities, AppStatus status, string? runningPath)
    {
        _control = control;
        _items = [.. items];

        Text = "WorkTrace – stoper ręczny";
        TopMost = true;
        ShowInTaskbar = false;
        FormBorderStyle = WinForms.FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = WinForms.FormStartPosition.CenterScreen;
        KeyPreview = true;
        AutoScaleMode = WinForms.AutoScaleMode.Font;
        AutoSize = true;
        AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink;
        Padding = new WinForms.Padding(10);
        Font = new Font("Segoe UI", 9f);

        _status.Text = status.RunningTimer is { } running
            ? $"Działa: {runningPath ?? "(bez tematu)"} od {Fmt.Time(running.StartUtc)}" + (running.Activity is { } a ? $" ({a})" : "")
            : "Stoper nie działa.";
        _stop.Enabled = status.RunningTimer is not null;

        _activity.Items.Add("");
        foreach (var activity in activities)
        {
            _activity.Items.Add(activity);
        }

        var layout = new WinForms.TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink,
            Dock = WinForms.DockStyle.Fill,
        };
        WinForms.Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new WinForms.Padding(0, 6, 0, 2) };

        foreach (var c in new WinForms.Control[] { _filter, _list, _activity, _note })
        {
            c.Width = 440;
        }

        var buttons = new WinForms.FlowLayoutPanel { AutoSize = true, FlowDirection = WinForms.FlowDirection.LeftToRight, Margin = new WinForms.Padding(0, 8, 0, 0) };
        buttons.Controls.AddRange([_start, _stop, _cancel]);

        layout.Controls.Add(_status);
        layout.Controls.Add(Caption("Temat"));
        layout.Controls.Add(_filter);
        layout.Controls.Add(_list);
        layout.Controls.Add(Caption("Rodzaj czynności"));
        layout.Controls.Add(_activity);
        layout.Controls.Add(Caption("Notatka"));
        layout.Controls.Add(_note);
        layout.Controls.Add(buttons);
        layout.Controls.Add(_error);
        Controls.Add(layout);

        AcceptButton = _start;
        CancelButton = _cancel;

        _filter.TextChanged += (_, _) => ApplyFilter();
        _filter.KeyDown += OnFilterKeyDown;
        _list.DoubleClick += async (_, _) => await StartAsync();
        _start.Click += async (_, _) => await StartAsync();
        _stop.Click += async (_, _) => await StopAsync();
        _cancel.Click += (_, _) => Close();
        KeyDown += async (_, e) =>
        {
            if (e.Control && e.KeyCode == WinForms.Keys.Enter && _stop.Enabled)
            {
                e.SuppressKeyPress = true;
                await StopAsync();
            }
        };

        ApplyFilter();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Activate();
        _filter.Focus();
    }

    private void OnFilterKeyDown(object? sender, WinForms.KeyEventArgs e)
    {
        if (_list.Items.Count == 0)
        {
            return;
        }

        if (e.KeyCode == WinForms.Keys.Down)
        {
            _list.SelectedIndex = Math.Min(_list.Items.Count - 1, _list.SelectedIndex + 1);
            e.Handled = true;
        }
        else if (e.KeyCode == WinForms.Keys.Up)
        {
            _list.SelectedIndex = Math.Max(0, _list.SelectedIndex - 1);
            e.Handled = true;
        }
    }

    private void ApplyFilter()
    {
        var filtered = QuickPickItem.Filter(_items, _filter.Text);
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var item in filtered)
        {
            _list.Items.Add(item);
        }

        if (_list.Items.Count > 0)
        {
            _list.SelectedIndex = 0;
        }

        _list.EndUpdate();
    }

    private async Task StartAsync()
    {
        if (_list.SelectedItem is not QuickPickItem item)
        {
            _error.Text = "Wybierz temat.";
            return;
        }

        await RunAsync(() => _control.StartTimerAsync(item.Topic.Id, _activity.Text, _note.Text));
    }

    private Task StopAsync() => RunAsync(() => _control.StopTimerAsync());

    private async Task RunAsync(Func<Task> action)
    {
        UseWaitCursor = true;
        try
        {
            await action();
            Close();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            _error.Text = ex.Message;
        }
        finally
        {
            UseWaitCursor = false;
        }
    }
}

/// <summary>One quick-pick line: a topic with its full path; recent topics first.</summary>
internal sealed record QuickPickItem(Topic Topic, string Path, bool IsRecent)
{
    public override string ToString() => (IsRecent ? "★ " : "   ") + Path;

    /// <summary>Recent topics first, then the others, each group keeping its order; non-archived only.</summary>
    public static IReadOnlyList<QuickPickItem> Build(TopicTree tree, IReadOnlyList<Topic> recent)
    {
        var recentIds = recent.Select(t => t.Id).ToHashSet();
        var result = recent.Where(t => !t.Archived).Select(t => new QuickPickItem(t, tree.PathOf(t.Id), true)).ToList();
        result.AddRange(tree.Flatten(t => !t.Archived)
            .Where(x => !recentIds.Contains(x.Topic.Id))
            .Select(x => new QuickPickItem(x.Topic, tree.PathOf(x.Topic.Id), false)));
        return result;
    }

    /// <summary>Every whitespace-separated term must occur in the path or the code (case-insensitive).</summary>
    public static IReadOnlyList<QuickPickItem> Filter(IEnumerable<QuickPickItem> items, string? filter)
    {
        var terms = (filter ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [.. items.Where(i => terms.All(term =>
            i.Path.Contains(term, StringComparison.CurrentCultureIgnoreCase)
            || (i.Topic.Code?.Contains(term, StringComparison.CurrentCultureIgnoreCase) ?? false)))];
    }
}

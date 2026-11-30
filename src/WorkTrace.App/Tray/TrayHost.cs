using System.Diagnostics;
using System.Drawing;
using WorkTrace.App.Hosting;
using WorkTrace.App.Runtime;
using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tray;

/// <summary>
/// Runs the notification-area icon on its own STA thread with a WinForms message loop, next to the ASP.NET Core
/// host in the same process. Every action goes through <see cref="IAppControl"/>; without it (not wired yet) the
/// menu only offers "Otwórz panel" and "Zakończ".
/// </summary>
public sealed class TrayHost(
    IHostApplicationLifetime lifetime,
    DashboardEndpoint endpoint,
    AppMode mode,
    IServiceProvider services,
    ILogger<TrayHost> logger) : IHostedService
{
    private const int RecentCount = 6;

    private readonly IAppControl? _control = services.GetService<IAppControl>();
    private readonly ITopicStore? _topics = services.GetService<ITopicStore>();
    private readonly ISettingsStore? _settings = services.GetService<ISettingsStore>();
    private readonly IManualEntryStore? _manual = services.GetService<IManualEntryStore>();
    private readonly CaptureEngine? _capture = services.GetService<CaptureEngine>();
    private readonly PromptPlanner _planner = new();
    private GapPromptForm? _gapPrompt;
    private Action? _balloonClick;

    private Thread? _thread;
    private WinForms.Control? _invoker;
    private WinForms.NotifyIcon? _icon;
    private HotkeyWindow? _hotkeyWindow;
    private QuickPickForm? _quickPick;
    private Icon? _currentIcon;
    private (TrayIcons.Kind, bool)? _currentIconKey;
    private string? _registeredHotkey;
    private TopicTree _tree = new([]);
    private IReadOnlyList<Topic> _recent = [];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => RunMessageLoop(ready))
        {
            IsBackground = true,
            Name = "worktrace-tray",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        return ready.Task;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (_control is not null)
        {
            _control.Changed -= OnChanged;
        }

        if (_capture is not null)
        {
            _capture.Ticked -= OnCaptureTick;
        }

        Post(WinForms.Application.ExitThread);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Opens the dashboard (token exchange URL) in the default browser, on its start page or on one of its own
    /// pages. Safe from any thread.
    /// </summary>
    public void OpenDashboard(string? page = null)
    {
        try
        {
            Process.Start(new ProcessStartInfo(page is null ? endpoint.AuthUrl : endpoint.AuthUrlFor(page)) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            logger.LogWarning("Could not open the dashboard in the default browser: {Error}", ex.GetType().Name);
        }
    }

    private void Post(Action action)
    {
        var invoker = _invoker;
        if (invoker is { IsHandleCreated: true, IsDisposed: false })
        {
            try
            {
                invoker.BeginInvoke(action);
            }
            catch (InvalidOperationException)
            {
                // The message loop is shutting down.
            }
        }
    }

    private void RunMessageLoop(TaskCompletionSource ready)
    {
        try
        {
            WinFormsSetup.EnsureInitialized();
            SynchronizationContext.SetSynchronizationContext(new WinForms.WindowsFormsSynchronizationContext());

            using var invoker = new WinForms.Control();
            invoker.CreateControl();
            _ = invoker.Handle;
            _invoker = invoker;

            using var menu = new WinForms.ContextMenuStrip();
            menu.Opening += (_, _) => BuildMenu(menu);
            BuildMenu(menu);

            using var icon = new WinForms.NotifyIcon
            {
                Text = "WorkTrace",
                ContextMenuStrip = menu,
                Visible = true,
            };
            _icon = icon;
            icon.DoubleClick += (_, _) => OpenDashboard();
            icon.BalloonTipClicked += (_, _) =>
            {
                var click = _balloonClick;
                _balloonClick = null;
                click?.Invoke();
            };
            icon.BalloonTipClosed += (_, _) => _balloonClick = null;
            UpdateIcon();
            if (endpoint.SavedPortConflict is { } portConflict)
            {
                // The saved port was blocked at start and replaced: say why, and where the new address is.
                _balloonClick = () => OpenDashboard(DashboardEndpoint.SettingsPage);
                icon.ShowBalloonTip(15000, "WorkTrace", PortConflictTexts.Notice(portConflict, endpoint.Port), WinForms.ToolTipIcon.Warning);
            }

            if (_control is not null)
            {
                using var hotkeys = new HotkeyWindow();
                _hotkeyWindow = hotkeys;
                hotkeys.Pressed += (_, _) => ShowQuickPick();
                _control.Changed += OnChanged;
                if (_capture is not null)
                {
                    _capture.Ticked += OnCaptureTick;
                }

                _ = RefreshAsync(registerHotkey: true);

                ready.TrySetResult();
                WinForms.Application.Run();
                _hotkeyWindow = null;
            }
            else
            {
                ready.TrySetResult();
                WinForms.Application.Run();
            }

            icon.Visible = false;
            _currentIcon?.Dispose();
        }
        catch (Exception ex)
        {
            ready.TrySetException(ex);
        }
    }

    private void OnChanged(object? sender, AppChangedEventArgs e) =>
        Post(() => _ = RefreshAsync(registerHotkey: e.Change.HasFlag(AppChange.Settings)));

    /// <summary>On the capture thread: decide the prompts, then show them on the UI thread.</summary>
    private void OnCaptureTick(object? sender, CaptureTick tick)
    {
        if (_control is null)
        {
            return;
        }

        var decision = _planner.Observe(tick, _control.Status);
        if (decision.RemindTimer is { } running)
        {
            var name = _control.Status.RunningTopic?.Name ?? "(bez tematu)";
            Post(() => ShowTimerReminder(running, name));
        }

        if (decision.Gap is { } gap && _manual is not null)
        {
            _ = OfferGapAsync(gap);
        }
    }

    private void ShowTimerReminder(ManualEntry running, string topicName)
    {
        if (_icon is null)
        {
            return;
        }

        _balloonClick = ShowQuickPick;
        _icon.ShowBalloonTip(10000, "WorkTrace", $"Stoper nadal działa: {topicName} (od {Fmt.Time(running.StartUtc)}). Zatrzymać?", WinForms.ToolTipIcon.Info);
    }

    private async Task OfferGapAsync(GapCandidate gap)
    {
        try
        {
            if (_control is null || _manual is null || _control.IsPausedAt(gap.EndUtc) || !await GapPrompts.IsUncoveredAsync(_manual, gap))
            {
                return;
            }

            var recent = await _control.GetRecentTopicsAsync(GapPromptForm.MaxTopics);
            Post(() => ShowGapPrompt(gap, recent));
        }
        catch (Exception ex)
        {
            logger.LogWarning(new EventId(400, "GapPromptFailed:" + ex.GetType().Name), "Gap prompt failed: {Error}", ex.GetType().Name);
        }
    }

    private void ShowGapPrompt(GapCandidate gap, IReadOnlyList<Topic> recent)
    {
        if (_control is null || _manual is null)
        {
            return;
        }

        if (_gapPrompt is { IsDisposed: false } old)
        {
            // The older gap stays on the Luki page.
            old.Close();
        }

        var control = _control;
        var manual = _manual;
        var choices = recent.Select(t => GapChoice.For(_tree, t)).ToList();
        var form = new GapPromptForm(
            gap,
            choices,
            topicId => GapPrompts.ResolveAsync(manual, control, gap, topicId),
            openGaps: () => OpenDashboard(DashboardEndpoint.GapsPage));
        form.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_gapPrompt, form))
            {
                _gapPrompt = null;
            }

            form.Dispose();
        };
        _gapPrompt = form;
        form.Show();
    }

    /// <summary>On the UI thread: reload recent topics, the topic tree and the hotkey, then repaint the icon.</summary>
    private async Task RefreshAsync(bool registerHotkey)
    {
        try
        {
            if (_control is not null && _topics is not null)
            {
                _tree = new TopicTree(await _topics.GetAllAsync());
                _recent = await _control.GetRecentTopicsAsync(RecentCount);
            }

            if (registerHotkey && _settings is not null && _hotkeyWindow is not null)
            {
                var text = (await _settings.GetAsync()).ManualTimerHotkey;
                if (text != _registeredHotkey)
                {
                    _registeredHotkey = text;
                    if (!Hotkey.TryParse(text, out var hotkey))
                    {
                        _hotkeyWindow.Unregister();
                        Balloon($"Nieprawidłowy skrót klawiszowy stopera: {text}");
                    }
                    else if (!_hotkeyWindow.Register(hotkey.Value))
                    {
                        Balloon($"Skrót {hotkey.Value} jest zajęty przez inny program.");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("Tray refresh failed: {Error}", ex.GetType().Name);
        }

        UpdateIcon();
    }

    private void UpdateIcon()
    {
        if (_icon is null)
        {
            return;
        }

        var status = _control?.Status;
        var key = (TrayIcons.KindOf(status), status?.RunningTimer is not null);
        if (_currentIconKey != key)
        {
            var old = _currentIcon;
            _currentIcon = TrayIcons.Create(key.Item1, key.Item2);
            _icon.Icon = _currentIcon;
            _currentIconKey = key;
            old?.Dispose();
        }

        _icon.Text = Tooltip(status);
    }

    internal string Tooltip(AppStatus? status)
    {
        var lines = new List<string> { mode.IsDemo ? "WorkTrace (demo)" : "WorkTrace" };
        if (status is null)
        {
            lines.Add("Rejestrowanie niepodłączone");
        }
        else
        {
            if (status.RunningTimer is { } running)
            {
                var name = status.RunningTopic?.Name ?? "?";
                lines.Add($"Stoper: {name} od {Fmt.Time(running.StartUtc)}");
            }

            if (status.IsPaused)
            {
                lines.Add(status.PausedUntilUtc is { } until ? $"Pauza do {Fmt.Time(until)}" : "Pauza do odwołania");
            }
            else
            {
                lines.Add("Rejestrowanie aktywne");
            }

            if (status.PrivateMode)
            {
                lines.Add("Tryb prywatny");
            }

            if (status.ActivePins.Count > 0)
            {
                lines.Add($"Czekam na: {status.ActivePins.Count}");
            }
        }

        var text = string.Join('\n', lines);
        return text.Length <= 127 ? text : text[..127];
    }

    private void BuildMenu(WinForms.ContextMenuStrip menu)
    {
        menu.Items.Clear();
        if (mode.IsDemo)
        {
            menu.Items.Add(new WinForms.ToolStripMenuItem("Tryb demo – dane przykładowe") { Enabled = false });
        }

        var open = new WinForms.ToolStripMenuItem("Otwórz panel", null, (_, _) => OpenDashboard());
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add(open);

        if (_control is not null)
        {
            var status = _control.Status;
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(TimerMenu(status));
            menu.Items.Add(PinMenu(status));
            menu.Items.Add(PauseMenu(status));
            menu.Items.Add(new WinForms.ToolStripMenuItem("Tryb prywatny", null, (_, _) => Run(c => c.SetPrivateModeAsync(!status.PrivateMode)))
            {
                Checked = status.PrivateMode,
            });
        }

        menu.Items.Add(new WinForms.ToolStripSeparator());
        // Which build is running, without opening the dashboard.
        menu.Items.Add(new WinForms.ToolStripMenuItem($"Wersja {ProductInfo.Current.Summary}") { Enabled = false });
        menu.Items.Add("Zakończ", null, (_, _) => lifetime.StopApplication());
    }

    private WinForms.ToolStripMenuItem TimerMenu(AppStatus status)
    {
        var item = new WinForms.ToolStripMenuItem(status.RunningTimer is null ? "Stoper ręczny" : "Stoper ręczny (działa)");
        if (status.RunningTimer is { } running)
        {
            var path = running.TopicId is { } id ? _tree.PathOf(id) : "(bez tematu)";
            item.DropDownItems.Add(new WinForms.ToolStripMenuItem(
                $"Zatrzymaj: {path} (od {Fmt.Time(running.StartUtc)})", null, (_, _) => Run(c => c.StopTimerAsync())));
            item.DropDownItems.Add(new WinForms.ToolStripSeparator());
        }

        foreach (var topic in _recent)
        {
            var id = topic.Id;
            item.DropDownItems.Add(new WinForms.ToolStripMenuItem($"Start: {_tree.PathOf(id)}", null,
                (_, _) => Run(c => c.StartTimerAsync(id, null, null)))
            {
                Checked = status.RunningTimer?.TopicId == id,
            });
        }

        if (_recent.Count > 0)
        {
            item.DropDownItems.Add(new WinForms.ToolStripSeparator());
        }

        var hotkey = _registeredHotkey is not null && Hotkey.TryParse(_registeredHotkey, out var hk) ? $"\t{hk}" : "";
        item.DropDownItems.Add(new WinForms.ToolStripMenuItem($"Wybierz temat…{hotkey}", null, (_, _) => ShowQuickPick()));
        return item;
    }

    private WinForms.ToolStripMenuItem PinMenu(AppStatus status)
    {
        var item = new WinForms.ToolStripMenuItem("Czekam na to");
        var pinned = status.ActivePins.Select(p => p.TopicId).ToHashSet();
        foreach (var topicId in pinned)
        {
            var id = topicId;
            item.DropDownItems.Add(new WinForms.ToolStripMenuItem($"Odepnij: {_tree.PathOf(id)}", null, (_, _) => Run(c => c.UnpinAsync(id)))
            {
                Checked = true,
            });
        }

        if (pinned.Count > 0)
        {
            item.DropDownItems.Add(new WinForms.ToolStripSeparator());
        }

        foreach (var topic in _recent.Where(t => !pinned.Contains(t.Id)))
        {
            var id = topic.Id;
            item.DropDownItems.Add(new WinForms.ToolStripMenuItem($"Przypnij: {_tree.PathOf(id)}", null, (_, _) => Run(c => c.PinAsync(id))));
        }

        if (item.DropDownItems.Count == 0)
        {
            item.DropDownItems.Add(new WinForms.ToolStripMenuItem("Brak ostatnich tematów") { Enabled = false });
        }

        return item;
    }

    private WinForms.ToolStripMenuItem PauseMenu(AppStatus status)
    {
        var title = status.IsPaused
            ? status.PausedUntilUtc is { } until ? $"Pauza (do {Fmt.Time(until)})" : "Pauza (do odwołania)"
            : "Pauza";
        var item = new WinForms.ToolStripMenuItem(title) { Checked = status.IsPaused };
        item.DropDownItems.Add("15 minut", null, (_, _) => Run(c => c.PauseAsync(TimeSpan.FromMinutes(15))));
        item.DropDownItems.Add("1 godzina", null, (_, _) => Run(c => c.PauseAsync(TimeSpan.FromHours(1))));
        item.DropDownItems.Add("Do odwołania", null, (_, _) => Run(c => c.PauseAsync(null)));
        item.DropDownItems.Add(new WinForms.ToolStripSeparator());
        item.DropDownItems.Add(new WinForms.ToolStripMenuItem("Wznów", null, (_, _) => Run(c => c.ResumeAsync())) { Enabled = status.IsPaused });
        return item;
    }

    private async void Run(Func<IAppControl, Task> action)
    {
        if (_control is null)
        {
            return;
        }

        try
        {
            await action(_control);
        }
        catch (Exception ex)
        {
            Balloon(ex is InvalidOperationException or ArgumentException ? ex.Message : "Operacja nie powiodła się.");
            logger.LogWarning("Tray action failed: {Error}", ex.GetType().Name);
        }
    }

    private async void ShowQuickPick()
    {
        if (_control is null)
        {
            return;
        }

        if (_quickPick is { IsDisposed: false })
        {
            _quickPick.Activate();
            return;
        }

        try
        {
            await RefreshAsync(registerHotkey: false);
            var activities = _settings is null ? [] : (await _settings.GetAsync()).Activities;
            var status = _control.Status;
            var runningPath = status.RunningTimer?.TopicId is { } id ? _tree.PathOf(id) : null;
            var form = new QuickPickForm(_control, QuickPickItem.Build(_tree, _recent), activities, status, runningPath);
            form.FormClosed += (_, _) =>
            {
                _quickPick = null;
                form.Dispose();
            };
            _quickPick = form;
            form.Show();
            form.Activate();
        }
        catch (Exception ex)
        {
            logger.LogWarning("Quick pick failed: {Error}", ex.GetType().Name);
        }
    }

    private void Balloon(string message)
    {
        _balloonClick = null;
        _icon?.ShowBalloonTip(5000, "WorkTrace", message, WinForms.ToolTipIcon.Warning);
    }
}

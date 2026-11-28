using WorkTrace.Core.Model;

namespace WorkTrace.App.Services;

/// <summary>Snapshot of the app-level state shown by the tray and the dashboard header.</summary>
/// <param name="IsPaused">Tracking is paused now (the capture loop must record <see cref="SessionState.Paused"/>).</param>
/// <param name="PausedUntilUtc">End of a timed pause; null while not paused or paused until resumed.</param>
/// <param name="PrivateMode">Every signal is recorded as the private placeholder (<see cref="TrackerSettings.PrivateMode"/>).</param>
/// <param name="RunningTimer">The running manual timer, if any.</param>
/// <param name="RunningTopic">Topic of <paramref name="RunningTimer"/>, if it has one.</param>
/// <param name="ActivePins">Active "Czekam na to" pins.</param>
/// <param name="IsDemo">The app runs on synthetic in-memory data.</param>
public sealed record AppStatus(
    bool IsPaused,
    DateTimeOffset? PausedUntilUtc,
    bool PrivateMode,
    ManualEntry? RunningTimer,
    Topic? RunningTopic,
    IReadOnlyList<Pin> ActivePins,
    bool IsDemo)
{
    public static AppStatus Initial(bool isDemo) => new(false, null, false, null, null, [], isDemo);
}

/// <summary>What changed; lets listeners skip work they do not need.</summary>
[Flags]
public enum AppChange
{
    None = 0,
    Pause = 1,
    PrivateMode = 2,
    ManualTimer = 4,
    Pins = 8,
    Settings = 16,
    /// <summary>Topics, rules, manual entries or other stored data changed (dashboard edits).</summary>
    Data = 32,
}

public sealed class AppChangedEventArgs(AppChange change) : EventArgs
{
    public AppChange Change { get; } = change;
}

/// <summary>
/// The single entry point for everything the tray, the hotkey quick-pick and the dashboard do to the running
/// app: pause, private mode, manual timer, pins and change notifications. The capture loop (integration phase)
/// reads <see cref="IsPausedAt"/> and <see cref="Status"/>.PrivateMode on each tick and listens to
/// <see cref="Changed"/>. Thread-safe; <see cref="Changed"/> may be raised on any thread.
/// </summary>
public interface IAppControl
{
    /// <summary>Current state. Cheap; never blocks on storage.</summary>
    AppStatus Status { get; }

    event EventHandler<AppChangedEventArgs>? Changed;

    /// <summary>Loads the running timer, pins and private mode from storage. Call once at startup.</summary>
    Task InitializeAsync(CancellationToken ct = default);

    /// <summary>True when tracking is paused at <paramref name="atUtc"/>.</summary>
    bool IsPausedAt(DateTimeOffset atUtc);

    /// <summary>Pauses for <paramref name="duration"/>, or until <see cref="ResumeAsync"/> when null.</summary>
    Task PauseAsync(TimeSpan? duration, CancellationToken ct = default);

    Task ResumeAsync(CancellationToken ct = default);

    /// <summary>Persists <see cref="TrackerSettings.PrivateMode"/>.</summary>
    Task SetPrivateModeAsync(bool enabled, CancellationToken ct = default);

    /// <summary>Starts the manual timer; a running timer is stopped first (at most one runs).</summary>
    Task<ManualEntry> StartTimerAsync(long topicId, string? activity, string? note, CancellationToken ct = default);

    /// <summary>Stops the running timer (capped at <see cref="TrackerSettings.ManualTimerMaxHours"/>); null when none ran.</summary>
    Task<ManualEntry?> StopTimerAsync(CancellationToken ct = default);

    /// <summary>Pins the topic ("Czekam na to"); an existing active pin is returned unchanged.</summary>
    Task<Pin> PinAsync(long topicId, string? note = null, CancellationToken ct = default);

    /// <summary>Ends every active pin of the topic.</summary>
    Task UnpinAsync(long topicId, CancellationToken ct = default);

    /// <summary>
    /// Non-archived topics most recently used by manual entries and pins, most recent first, at most
    /// <paramref name="count"/>. Quick-pick lists show these first, then everything else.
    /// </summary>
    Task<IReadOnlyList<Topic>> GetRecentTopicsAsync(int count, CancellationToken ct = default);

    /// <summary>Re-reads storage-backed state and raises <see cref="Changed"/>; call after editing data or settings.</summary>
    Task NotifyChangedAsync(AppChange change, CancellationToken ct = default);

    /// <summary>
    /// Periodic housekeeping (called by the service's own timer, exposed for tests and the capture loop):
    /// ends an expired pause, hard-stops a timer past <see cref="TrackerSettings.ManualTimerMaxHours"/>,
    /// ends pins past <see cref="TrackerSettings.PinMaxMinutes"/>.
    /// </summary>
    Task TickAsync(CancellationToken ct = default);
}

using WorkTrace.App.Runtime;
using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tray;

/// <summary>An away period offered for one-click resolution.</summary>
public sealed record GapCandidate(DateTimeOffset StartUtc, DateTimeOffset EndUtc)
{
    public TimeSpan Length => EndUtc - StartUtc;
}

/// <summary>What the tray should show after one capture tick.</summary>
/// <param name="RemindTimer">Show the forgotten-timer notification for this running entry.</param>
public sealed record PromptDecision(ManualEntry? RemindTimer, GapCandidate? Gap)
{
    public static PromptDecision None { get; } = new(null, null);
}

/// <summary>
/// Decides the two tray prompts from the stream of capture ticks. Pure state machine (no UI, no storage);
/// thread-safe.
/// <list type="bullet">
/// <item>Forgotten timer: a manual timer runs and the session has been Active without interruption for
/// <see cref="TrackerSettings.ManualTimerReminderMinutes"/>; at most once per reminder period.</item>
/// <item>Gap: back in Active after Idle, Locked or Suspended (a sleep shows up as a jump between ticks) lasting at
/// least <see cref="TrackerSettings.MinGapMinutes"/>, while tracking is not paused. A pause in between cancels it.
/// Coverage by manual entries is checked by the caller.</item>
/// </list>
/// </summary>
public sealed class PromptPlanner
{
    /// <summary>
    /// Longer away periods (a night) are not prompted: the question would come every morning. They still appear on
    /// the gaps page.
    /// </summary>
    public static readonly TimeSpan MaxPromptedAway = TimeSpan.FromHours(8);

    private readonly Lock _sync = new();
    private DateTimeOffset? _activeSince;
    private DateTimeOffset? _awaySince;
    private DateTimeOffset? _lastReminder;
    private long? _remindedTimerId;

    public PromptDecision Observe(CaptureTick tick, AppStatus status)
    {
        lock (_sync)
        {
            var settings = tick.Settings;
            var at = tick.AtUtc;
            GapCandidate? gap = null;

            // A jump between ticks (sleep, hang) is time away from the computer.
            if (tick.PreviousAtUtc is { } previous
                && (tick.Discontinuity || at - previous > TimeSpan.FromSeconds(Math.Max(1, settings.MaxSnapshotGapSeconds))))
            {
                _awaySince ??= previous;
                _activeSince = null;
            }

            switch (tick.State)
            {
                case SessionState.Paused:
                    _awaySince = null;
                    _activeSince = null;
                    break;
                case SessionState.Idle or SessionState.Locked or SessionState.Suspended:
                    _awaySince ??= at;
                    _activeSince = null;
                    break;
                case SessionState.Active:
                    if (_awaySince is { } since && !status.IsPaused
                        && at - since >= TimeSpan.FromMinutes(Math.Max(1, settings.MinGapMinutes))
                        && at - since <= MaxPromptedAway)
                    {
                        gap = new GapCandidate(since, at);
                    }

                    _awaySince = null;
                    _activeSince ??= at;
                    break;
            }

            ManualEntry? remind = null;
            if (status.RunningTimer is not { } running)
            {
                _remindedTimerId = null;
                _lastReminder = null;
            }
            else
            {
                if (_remindedTimerId != running.Id)
                {
                    _remindedTimerId = running.Id;
                    _lastReminder = null;
                }

                var period = TimeSpan.FromMinutes(settings.ManualTimerReminderMinutes);
                if (settings.ManualTimerReminderMinutes > 0
                    && tick.State == SessionState.Active
                    && _activeSince is { } activeSince
                    && at - activeSince >= period
                    && at - running.StartUtc >= period
                    && (_lastReminder is not { } last || at - last >= period))
                {
                    remind = running;
                    _lastReminder = at;
                }
            }

            return remind is null && gap is null ? PromptDecision.None : new PromptDecision(remind, gap);
        }
    }
}

/// <summary>Storage side of the gap prompt.</summary>
public static class GapPrompts
{
    /// <summary>True when no manual entry (break entries and a running timer included) overlaps the gap.</summary>
    public static async Task<bool> IsUncoveredAsync(IManualEntryStore manual, GapCandidate gap, CancellationToken ct = default) =>
        (await manual.GetAsync(gap.StartUtc, gap.EndUtc, ct)).Count == 0;

    /// <summary>
    /// Resolves the gap with one click: a manual entry with origin Gap covering it, for the topic or as a break
    /// (<paramref name="topicId"/> null), then notifies <see cref="AppChange.Data"/>.
    /// </summary>
    public static async Task<ManualEntry> ResolveAsync(IManualEntryStore manual, IAppControl control, GapCandidate gap, long? topicId, CancellationToken ct = default)
    {
        var entry = await manual.CreateAsync(new ManualEntry
        {
            TopicId = topicId,
            StartUtc = gap.StartUtc,
            EndUtc = gap.EndUtc,
            Origin = ManualEntryOrigin.Gap,
            Note = topicId is null ? "Przerwa" : null,
        }, ct);
        await control.NotifyChangedAsync(AppChange.Data, ct);
        return entry;
    }

    /// <summary>"1 h 15 min", "45 min", "2 h".</summary>
    public static string Length(TimeSpan span)
    {
        var minutes = (long)Math.Round(Math.Max(0, span.TotalMinutes), MidpointRounding.AwayFromZero);
        var hours = minutes / 60;
        var rest = minutes % 60;
        return hours == 0 ? $"{rest} min" : rest == 0 ? $"{hours} h" : $"{hours} h {rest} min";
    }

    public static string Question(GapCandidate gap) => $"{Title(gap)} — co robiłeś?";

    /// <summary>"Nie było Cię 1 h 15 min".</summary>
    public static string Title(GapCandidate gap) => $"Nie było Cię {Length(gap.Length)}";

    /// <summary>"12:10–13:25 · Co wtedy robiłeś?", in local time.</summary>
    public static string Subtitle(GapCandidate gap, TimeZoneInfo? zone = null) =>
        $"{Fmt.Time(gap.StartUtc, zone)}–{Fmt.Time(gap.EndUtc, zone)} · Co wtedy robiłeś?";
}

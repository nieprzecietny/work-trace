namespace WorkTrace.Core.Model;

/// <summary>User-tunable settings. Persisted as one JSON document; every property must have a safe default.</summary>
public sealed record TrackerSettings
{
    // ---- Allocation ----

    /// <summary>Share of time the foreground thread gets in weighted mode when background threads exist (0..1).</summary>
    public double ForegroundWeight { get; init; } = 0.70;

    /// <summary>A background topic stays active this long after its last touch (global default; topics may override).</summary>
    public int DecayMinutes { get; init; } = 15;

    /// <summary>A focus shorter than this does not count as a touch (alt-tab pass-through).</summary>
    public int MinTouchSeconds { get; init; } = 3;

    /// <summary>No input for this long switches the session to Idle; the time before the threshold still counts as active.</summary>
    public int IdleThresholdSeconds { get; init; } = 300;

    /// <summary>Idle/locked periods shorter than this are not reported as gaps.</summary>
    public int MinGapMinutes { get; init; } = 5;

    /// <summary>
    /// False (default): when the foreground is private or ignored it keeps its share unbilled and background
    /// threads only split the remainder. True: background threads take the whole time.
    /// </summary>
    public bool PrivateForegroundReleasesShare { get; init; }

    public AllocationMode DefaultMode { get; init; } = AllocationMode.Weighted;

    /// <summary>Report rounding in minutes per topic per day; 0 disables rounding.</summary>
    public int RoundingMinutes { get; init; }

    // ---- Manual timer and pins ----

    public int ManualTimerMaxHours { get; init; } = 4;

    /// <summary>Remind about a running manual timer after this much continuous computer activity.</summary>
    public int ManualTimerReminderMinutes { get; init; } = 10;

    /// <summary>A pin expires by itself after this long; 0 means never.</summary>
    public int PinMaxMinutes { get; init; } = 120;

    /// <summary>Global hotkey that opens the manual-timer quick pick.</summary>
    public string ManualTimerHotkey { get; init; } = "Ctrl+Alt+T";

    /// <summary>Quick-pick activity kinds for manual entries.</summary>
    public IReadOnlyList<string> Activities { get; init; } = ["lutowanie", "montaż", "pomiary", "telefon", "spotkanie"];

    // ---- Classification and learning ----

    /// <summary>Model confidence at or above this assigns automatically.</summary>
    public double ModelAutoThreshold { get; init; } = 0.85;

    /// <summary>Model confidence at or above this (and below auto) creates a suggestion.</summary>
    public double ModelSuggestThreshold { get; init; } = 0.50;

    /// <summary>Minimum labelled examples per topic before the model is trained.</summary>
    public int ModelMinExamplesPerTopic { get; init; } = 5;

    /// <summary>A mined pattern needs at least this many confirmed signals.</summary>
    public int RuleMiningMinSupport { get; init; } = 3;

    /// <summary>A mined pattern must point at one topic with at least this purity.</summary>
    public double RuleMiningMinPurity { get; init; } = 0.95;

    // ---- Privacy and retention ----

    /// <summary>Untriaged unknown signals lose their content after this many days.</summary>
    public int UnknownRetentionDays { get; init; } = 14;

    /// <summary>When on, every signal is recorded as the private placeholder.</summary>
    public bool PrivateMode { get; init; }

    // ---- Capture ----

    /// <summary>Capture tick in seconds: foreground window and snapshot cadence.</summary>
    public int TickSeconds { get; init; } = 2;

    /// <summary>A gap between snapshots longer than this is treated as a discontinuity (sleep, hang).</summary>
    public int MaxSnapshotGapSeconds { get; init; } = 30;

    /// <summary>Names of collectors the user switched off.</summary>
    public IReadOnlyList<string> DisabledCollectors { get; init; } = [];

    public bool Autostart { get; init; }

    /// <summary>Loopback port of the dashboard; 0 picks a free port at first start.</summary>
    public int DashboardPort { get; init; }

    // ---- Assistant access (MCP) ----

    /// <summary>
    /// Serves the MCP endpoint on the dashboard's loopback port, so an AI assistant can read topics and hours.
    /// Off by default: whatever a tool returns leaves the machine with the assistant's conversation.
    /// </summary>
    public bool McpEnabled { get; init; }

    /// <summary>
    /// Also lets MCP tools return the names of business signals assigned to topics and the notes of manual
    /// entries. Private, ignored and untriaged signals are never returned, whatever this says.
    /// </summary>
    public bool McpDetails { get; init; }

    /// <summary>Also lets MCP tools change data: manual timer, manual entries, gaps, pins.</summary>
    public bool McpActions { get; init; }
}

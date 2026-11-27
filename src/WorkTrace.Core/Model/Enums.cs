namespace WorkTrace.Core.Model;

/// <summary>Where a signal comes from. Values are persisted; never renumber.</summary>
public enum SignalSource
{
    /// <summary>A top-level window (process + title). Least specific.</summary>
    Window = 1,
    BrowserTab = 2,
    TerminalTab = 3,
    /// <summary>Remote Desktop session (target host).</summary>
    Rdp = 4,
    /// <summary>SSH session: PuTTY window or ssh.exe process (user@host).</summary>
    Ssh = 5,
    /// <summary>Context only: an active VPN connection. Never accrues time by itself.</summary>
    Vpn = 6,
    /// <summary>An open Office document (full path).</summary>
    OfficeDoc = 7,
    /// <summary>An Explorer window/tab location (local or UNC path).</summary>
    ExplorerPath = 8,
    /// <summary>Context only: a mapped drive or active SMB connection.</summary>
    SmbShare = 9,
}

/// <summary>
/// Privacy classification of a signal (hybrid policy).
/// Unknown: stored locally, waits for user triage, excluded from model training and from exports.
/// Business: may be classified automatically and used for training.
/// Private: never stored with content; only the per-source "(private)" placeholder accrues duration.
/// Ignored: stored, but excluded from billing and from the triage queue (side activity).
/// </summary>
public enum PrivacyClass
{
    Unknown = 0,
    Business = 1,
    Private = 2,
    Ignored = 3,
}

public enum SpanKind
{
    /// <summary>The signal existed (window open, session connected), foreground or not.</summary>
    Present = 1,
    /// <summary>The signal was the active item of the foreground window.</summary>
    Focused = 2,
}

public enum SessionState
{
    Active = 1,
    /// <summary>No keyboard/mouse input for longer than the idle threshold; screen unlocked.</summary>
    Idle = 2,
    Locked = 3,
    Suspended = 4,
    /// <summary>User paused tracking from the tray.</summary>
    Paused = 5,
}

public enum RuleAction
{
    AssignTopic = 1,
    /// <summary>Privacy gate: never store the content.</summary>
    MarkPrivate = 2,
    /// <summary>Privacy gate: store, but exclude from billing and triage.</summary>
    Ignore = 3,
    /// <summary>Privacy gate allow-list: classify automatically (e.g. a business domain).</summary>
    MarkBusiness = 4,
}

public enum RuleField
{
    /// <summary>Matches against the text and every attribute value.</summary>
    Any = 0,
    /// <summary>The signal text: raw title at the privacy gate, display name for stored signals.</summary>
    Text = 1,
    Process = 2,
    Host = 3,
    Domain = 4,
    Path = 5,
    User = 6,
    Session = 7,
    Adapter = 8,
    Share = 9,
    Ip = 10,
}

public enum MatchType
{
    Equals = 1,
    Contains = 2,
    Prefix = 3,
    Suffix = 4,
    /// <summary>* and ? wildcards.</summary>
    Glob = 5,
    Regex = 6,
    /// <summary>IPv4 CIDR, e.g. 10.20.0.0/16. Only meaningful for Host/Ip fields.</summary>
    Cidr = 7,
}

public enum RuleOrigin
{
    Manual = 1,
    /// <summary>Accepted from a rule-mining suggestion.</summary>
    Mined = 2,
    /// <summary>Seeded default (starter deny-list).</summary>
    Builtin = 3,
}

public enum Disposition
{
    Unassigned = 0,
    Topic = 1,
    Private = 2,
    Ignored = 3,
}

public enum AssignmentMethod
{
    None = 0,
    Label = 1,
    Rule = 2,
    Model = 3,
    Propagation = 4,
}

public enum ManualEntryOrigin
{
    /// <summary>Started/stopped with the manual timer (tray or hotkey).</summary>
    Timer = 1,
    /// <summary>Entered after the fact in the dashboard.</summary>
    Retro = 2,
    /// <summary>Created by resolving an idle/lock gap.</summary>
    Gap = 3,
}

public enum SuggestionKind
{
    /// <summary>Assign one signal to a topic (model or propagation).</summary>
    AssignSignal = 1,
    /// <summary>Promote a mined pattern to a rule. Payload: <see cref="NewRulePayload"/>.</summary>
    NewRule = 2,
    /// <summary>A group of unassigned signals sharing a key. Payload: <see cref="AssignGroupPayload"/>.</summary>
    AssignGroup = 3,
}

public enum SuggestionStatus
{
    Pending = 0,
    Accepted = 1,
    Rejected = 2,
}

public enum AllocationMode
{
    /// <summary>Foreground gets the configured weight, background threads split the rest. Default.</summary>
    Weighted = 1,
    /// <summary>Every active thread gets an equal part; sum equals wall-clock time.</summary>
    Equal = 2,
    /// <summary>Every active thread gets the full time; sum may exceed wall-clock time.</summary>
    Full = 3,
    /// <summary>Only the foreground thread accrues.</summary>
    ForegroundOnly = 4,
}

public enum AllocationBucket
{
    Topic = 1,
    Unassigned = 2,
    Private = 3,
    Ignored = 4,
}

public enum GapReason
{
    Idle = 1,
    Locked = 2,
    Suspended = 3,
}

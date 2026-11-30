using System.Collections.Frozen;

namespace WorkTrace.Core.Model;

/// <summary>Attribute keys shared by collectors, the normalizer, rules and the learner.</summary>
public static class AttrKeys
{
    // ---- Raw-only: allowed on RawSignal, NEVER persisted. The normalizer consumes and drops them. ----

    /// <summary>Process command line, already passed through <c>SecretRedactor.RedactCommandLine</c> by the collector.</summary>
    public const string CommandLine = "cmdline";
    /// <summary>
    /// Full URL of the active browser tab. The normalizer keeps the <see cref="Domain"/> and the address of the
    /// page (domain and path, in <see cref="Path"/>, with every path segment that is a value rather than a name
    /// replaced by "{id}"); the query, the fragment and credentials never survive.
    /// </summary>
    public const string Url = "url";
    /// <summary>Window class name. Used for normalization heuristics only.</summary>
    public const string WindowClass = "class";

    // ---- Persistable: copied to NormalizedSignal / Signal. ----

    public const string Host = "host";
    public const string User = "user";
    public const string Domain = "domain";
    public const string Path = "path";
    /// <summary>UNC root, e.g. \\server\share.</summary>
    public const string Share = "share";
    /// <summary>Saved session / profile name (PuTTY session, terminal profile).</summary>
    public const string Session = "session";
    /// <summary>Remote IP address of the connection.</summary>
    public const string Ip = "ip";
    public const string Port = "port";
    /// <summary>Network adapter / VPN connection name.</summary>
    public const string Adapter = "adapter";
    /// <summary>Friendly application name, e.g. "chrome", "excel".</summary>
    public const string App = "app";
    /// <summary>File name with extension.</summary>
    public const string File = "file";
    /// <summary>File extension without the dot, lower-case.</summary>
    public const string Ext = "ext";

    /// <summary>The only keys the normalizer may copy into a persisted signal.</summary>
    public static readonly FrozenSet<string> Persistable = new[]
    {
        Host, User, Domain, Path, Share, Session, Ip, Port, Adapter, App, File, Ext,
    }.ToFrozenSet(StringComparer.Ordinal);
}

/// <summary>
/// What a collector saw. In-memory only: may contain sensitive text and must never be persisted or logged.
/// </summary>
public sealed record RawSignal
{
    public required SignalSource Source { get; init; }

    /// <summary>Lower-case executable name without extension ("mstsc", "chrome"). Empty when not applicable.</summary>
    public string Process { get; init; } = "";

    /// <summary>Raw window/tab title, or a descriptive text for non-window signals.</summary>
    public string Title { get; init; } = "";

    /// <summary>Top-level window the signal belongs to; 0 for signals not tied to a window (VPN, SMB, ssh process).</summary>
    public nint WindowHandle { get; init; }

    /// <summary>
    /// True when this is the active item inside its window (the selected tab). Single-item windows are always active.
    /// The capture loop derives focus from: WindowHandle == foreground window AND IsActiveInWindow.
    /// </summary>
    public bool IsActiveInWindow { get; init; } = true;

    /// <summary>The collector determined this belongs to an incognito / InPrivate window.</summary>
    public bool IsPrivateWindow { get; init; }

    /// <summary>Collector-provided attributes keyed by <see cref="AttrKeys"/>.</summary>
    public IReadOnlyDictionary<string, string> Attributes { get; init; } = FrozenDictionary<string, string>.Empty;
}

/// <summary>Stable identity of a signal. Unique in storage.</summary>
public readonly record struct SignalKey(SignalSource Source, string Process, string Key)
{
    /// <summary>Key of the per-source placeholder that accrues the duration of private activity.</summary>
    public const string PrivateKey = "(private)";

    /// <summary>Key of the per-source placeholder that unknown signals collapse into after retention expires.</summary>
    public const string ExpiredKey = "(expired)";

    public static SignalKey PrivatePlaceholder(SignalSource source) => new(source, "", PrivateKey);

    public static SignalKey ExpiredPlaceholder(SignalSource source) => new(source, "", ExpiredKey);

    public bool IsPlaceholder => Key is PrivateKey or ExpiredKey;
}

/// <summary>A signal after the privacy gate and normalization. Safe to persist.</summary>
public sealed record NormalizedSignal
{
    public required SignalKey Identity { get; init; }

    /// <summary>Human-readable name shown in the dashboard.</summary>
    public required string DisplayName { get; init; }

    public required PrivacyClass Privacy { get; init; }

    /// <summary>Only keys from <see cref="AttrKeys.Persistable"/>.</summary>
    public IReadOnlyDictionary<string, string> Attributes { get; init; } = FrozenDictionary<string, string>.Empty;

    public nint WindowHandle { get; init; }

    public bool IsActiveInWindow { get; init; } = true;

    /// <summary>The placeholder that replaces any private signal: keeps the window linkage, drops all content.</summary>
    public static NormalizedSignal PrivatePlaceholder(SignalSource source, nint windowHandle, bool isActiveInWindow) => new()
    {
        Identity = SignalKey.PrivatePlaceholder(source),
        DisplayName = "(prywatne)",
        Privacy = PrivacyClass.Private,
        WindowHandle = windowHandle,
        IsActiveInWindow = isActiveInWindow,
    };
}

/// <summary>A persisted signal.</summary>
public sealed record Signal
{
    public required long Id { get; init; }
    public required SignalKey Identity { get; init; }
    public required string DisplayName { get; init; }
    public required PrivacyClass Privacy { get; init; }
    public IReadOnlyDictionary<string, string> Attributes { get; init; } = FrozenDictionary<string, string>.Empty;
    public required DateTimeOffset FirstSeenUtc { get; init; }
    public required DateTimeOffset LastSeenUtc { get; init; }

    public SignalSource Source => Identity.Source;
}

/// <summary>
/// How specific a source is when several signals describe the same foreground window.
/// The most specific signal that has a decision (topic / private / ignored) determines the foreground thread.
/// </summary>
public static class SignalSpecificity
{
    public static int Of(SignalSource source) => source switch
    {
        SignalSource.Rdp => 60,
        SignalSource.Ssh => 60,
        SignalSource.OfficeDoc => 50,
        SignalSource.BrowserTab => 50,
        SignalSource.TerminalTab => 50,
        SignalSource.ExplorerPath => 40,
        SignalSource.Window => 10,
        // Context-only sources never take part in foreground resolution.
        SignalSource.Vpn => 0,
        SignalSource.SmbShare => 0,
        _ => 0,
    };

    /// <summary>Context-only sources provide evidence for classification but never accrue time.</summary>
    public static bool IsContextOnly(SignalSource source) => source is SignalSource.Vpn or SignalSource.SmbShare;
}

using System.Collections.Frozen;
using System.Globalization;
using System.Text.RegularExpressions;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using WorkTrace.Core.Privacy;

namespace WorkTrace.Core.Signals;

/// <summary>
/// Privacy gate and normalization (see <see cref="ISignalNormalizer"/>).
///
/// Order: private mode / private window (collector flag or a browser title marker) -> placeholder;
/// extract attributes (dropping noise); gate rules on facts built from the raw title, the normalized process
/// and the extracted attributes (first match: MarkPrivate -> placeholder, Ignore -> Ignored,
/// MarkBusiness -> Business); otherwise Window and BrowserTab are Unknown and every other source Business.
///
/// Keys (<see cref="SignalKey.Key"/>, always lower-case; Process is the lower-case executable name):
/// <list type="bullet">
/// <item>Window: the normalized title. Browser processes: <see cref="BrowserWindowKey"/>, display name = browser name, attr app.</item>
/// <item>BrowserTab: "{place} | {title}", or the place alone (untitled / URL-like title), or the title alone (no
/// domain). The place is the address of the page (<see cref="SignalText.WebAddressOf"/>: domain and path, kept
/// in attr path), or the domain for a start page.</item>
/// <item>TerminalTab: "user@host" when the title shows it, else the working directory, else the title.</item>
/// <item>Rdp: "host" ("host:port" for a non-default port), else "rdp:{.rdp file stem}".</item>
/// <item>Ssh: "[user@]host" ("[user@]host:port" for a non-default port), else "session:{saved session}".</item>
/// <item>OfficeDoc: the full path (local, UNC or an http(s) document URL without query), else "file:{file name}".</item>
/// <item>ExplorerPath: the normalized file-system path. Vpn: the adapter name. SmbShare: "\\server\share".</item>
/// </list>
/// Stable values (collector attributes, command line) win over values parsed from a title, so a key does not
/// flip when a remote shell rewrites its title. The raw command line and window class never survive; of a URL
/// only the domain and, for a browser tab or a document, the path do, never the query, fragment or credentials.
/// </summary>
public sealed partial class SignalNormalizer : ISignalNormalizer
{
    /// <summary>Key of the single generic Window signal of each browser process.</summary>
    public const string BrowserWindowKey = "(browser)";

    /// <summary>Attribute values are capped at this many characters.</summary>
    public const int MaxAttributeLength = 512;

    private const int MaxKeyLength = 512;

    private static readonly FrozenDictionary<SignalSource, FrozenSet<string>> AllowedKeys =
        new Dictionary<SignalSource, FrozenSet<string>>
        {
            [SignalSource.Window] = Set(AttrKeys.App),
            [SignalSource.BrowserTab] = Set(AttrKeys.Domain, AttrKeys.Path, AttrKeys.App),
            [SignalSource.TerminalTab] = Set(AttrKeys.User, AttrKeys.Host, AttrKeys.Path, AttrKeys.Session, AttrKeys.App, AttrKeys.Ip, AttrKeys.Port),
            [SignalSource.Rdp] = Set(AttrKeys.Host, AttrKeys.Port, AttrKeys.Ip, AttrKeys.User, AttrKeys.Session),
            [SignalSource.Ssh] = Set(AttrKeys.Host, AttrKeys.Port, AttrKeys.Ip, AttrKeys.User, AttrKeys.Session),
            [SignalSource.OfficeDoc] = Set(AttrKeys.Path, AttrKeys.File, AttrKeys.Ext, AttrKeys.Share, AttrKeys.Host, AttrKeys.Ip, AttrKeys.Domain, AttrKeys.App),
            [SignalSource.ExplorerPath] = Set(AttrKeys.Path, AttrKeys.Share, AttrKeys.Host, AttrKeys.Ip),
            [SignalSource.Vpn] = Set(AttrKeys.Adapter, AttrKeys.Host, AttrKeys.Ip),
            [SignalSource.SmbShare] = Set(AttrKeys.Share, AttrKeys.Host, AttrKeys.Path, AttrKeys.Ip),
        }.ToFrozenDictionary();

    private readonly IRuleMatcher matcher;

    public SignalNormalizer(IRuleMatcher matcher)
    {
        this.matcher = matcher ?? throw new ArgumentNullException(nameof(matcher));
    }

    public NormalizedSignal? Normalize(RawSignal raw, PrivacyPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(raw);
        policy ??= PrivacyPolicy.Empty;

        try
        {
            return NormalizeCore(raw, policy);
        }
        catch (RegexMatchTimeoutException)
        {
            // A heuristic could not decide in time: store nothing but keep the duration.
            return Placeholder(raw);
        }
    }

    private NormalizedSignal? NormalizeCore(RawSignal raw, PrivacyPolicy policy)
    {
        if (policy.PrivateMode || raw.IsPrivateWindow)
        {
            return Placeholder(raw);
        }

        // A console or terminal title is often the running command line ("cmd.exe - mysql -u root -pSECRET"),
        // so every title goes through the redactor before anything below can turn it into a key or a name.
        if (raw.Title.Length > 0)
        {
            var redacted = SecretRedactor.RedactCommandLine(raw.Title);
            if (!string.Equals(redacted, raw.Title, StringComparison.Ordinal))
            {
                raw = raw with { Title = redacted };
            }
        }

        var process = KnownApps.NormalizeProcess(raw.Process);
        var isBrowser = KnownApps.IsBrowser(process);
        if ((raw.Source == SignalSource.BrowserTab || (isBrowser && raw.Source == SignalSource.Window))
            && TitleText.HasPrivateBrowsingMarker(raw.Title))
        {
            return Placeholder(raw);
        }

        var extracted = raw.Source switch
        {
            SignalSource.Window => Window(raw, process, isBrowser),
            SignalSource.BrowserTab => BrowserTab(raw, process),
            SignalSource.TerminalTab => TerminalTab(raw, process),
            SignalSource.Rdp => Rdp(raw, process),
            SignalSource.Ssh => Ssh(raw, process),
            SignalSource.OfficeDoc => OfficeDoc(raw, process),
            SignalSource.ExplorerPath => ExplorerPath(raw),
            SignalSource.Vpn => Vpn(raw),
            SignalSource.SmbShare => SmbShare(raw),
            _ => null,
        };

        if (extracted is null)
        {
            return null;
        }

        var attributes = Finish(raw.Source, extracted.Attributes);
        var facts = new SignalFacts(raw.Source, process, raw.Title ?? "", attributes);
        var gate = matcher.FirstMatch(policy.GateRules.Where(IsGateRule), facts);

        PrivacyClass privacy;
        switch (gate?.Action)
        {
            case RuleAction.MarkPrivate:
                return Placeholder(raw);
            case RuleAction.Ignore:
                privacy = PrivacyClass.Ignored;
                break;
            case RuleAction.MarkBusiness:
                privacy = PrivacyClass.Business;
                break;
            default:
                privacy = raw.Source is SignalSource.Window or SignalSource.BrowserTab ? PrivacyClass.Unknown : PrivacyClass.Business;
                break;
        }

        var key = TitleText.Cap(extracted.Key.ToLowerInvariant(), MaxKeyLength);
        return new NormalizedSignal
        {
            Identity = new SignalKey(raw.Source, process, key),
            DisplayName = TitleText.Cap(extracted.DisplayName, TitleText.MaxLength),
            Privacy = privacy,
            Attributes = attributes,
            WindowHandle = raw.WindowHandle,
            IsActiveInWindow = raw.IsActiveInWindow,
        };
    }

    private static bool IsGateRule(Rule rule) =>
        rule.Action is RuleAction.MarkPrivate or RuleAction.Ignore or RuleAction.MarkBusiness;

    private static NormalizedSignal Placeholder(RawSignal raw) =>
        NormalizedSignal.PrivatePlaceholder(raw.Source, raw.WindowHandle, raw.IsActiveInWindow);

    // ---------------------------------------------------------------- per source

    private static Extraction? Window(RawSignal raw, string process, bool isBrowser)
    {
        var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
        if (process.Length > 0)
        {
            attrs[AttrKeys.App] = process;
        }

        if (IsShellNoise(raw, process))
        {
            return null;
        }

        if (isBrowser)
        {
            // Never the page title: that would leak the active tab.
            return new Extraction(BrowserWindowKey, KnownApps.Browsers[process], attrs);
        }

        var title = TitleText.Normalize(raw.Title);
        return title.Length == 0 ? null : new Extraction(title, title, attrs);
    }

    private static bool IsShellNoise(RawSignal raw, string process)
    {
        if (KnownApps.ShellProcesses.Contains(process))
        {
            return true;
        }

        if (raw.Attributes.TryGetValue(AttrKeys.WindowClass, out var windowClass) && KnownApps.ShellWindowClasses.Contains(windowClass.Trim()))
        {
            return true;
        }

        return process == "explorer" && KnownApps.ShellTitles.Contains(TitleText.Clean(raw.Title));
    }

    private static Extraction? BrowserTab(RawSignal raw, string process)
    {
        var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
        if (process.Length > 0)
        {
            attrs[AttrKeys.App] = process;
        }

        var url = Attr(raw, AttrKeys.Url);
        var domain = SignalText.DomainOf(url) ?? SignalText.NormalizeDomain(Attr(raw, AttrKeys.Domain));
        if (domain is not null)
        {
            attrs[AttrKeys.Domain] = domain;
        }

        // Where on the site the page is. It tells apart pages that share a title ("All workflows" of two
        // repositories), so it is part of the key; the query and the fragment are never kept.
        var address = SignalText.WebAddressOf(url);
        if (address is not null)
        {
            attrs[AttrKeys.Path] = address;
        }

        var title = TitleText.StripBrowserSuffix(TitleText.Clean(raw.Title));
        if (TitleText.LooksLikeUrl(title))
        {
            // Untitled pages show their address, query included: the title is dropped and the domain stands in.
            title = "";
        }

        title = TitleText.Cap(title, TitleText.MaxLength);
        if (domain is null)
        {
            if (title.Length == 0 || KnownApps.EmptyTabTitles.Contains(title))
            {
                return null;
            }

            return new Extraction(title, title, attrs);
        }

        // The name of an untitled page stays the domain: names are what the assistant endpoint may return, the
        // address is not.
        var place = address ?? domain;
        return title.Length == 0
            ? new Extraction(place, domain, attrs)
            : new Extraction($"{place} | {title}", title, attrs);
    }

    private static Extraction? TerminalTab(RawSignal raw, string process)
    {
        var attrs = CollectorAttributes(raw);
        if (process.Length > 0)
        {
            attrs.TryAdd(AttrKeys.App, process);
        }

        var title = TitleText.Normalize(raw.Title);
        if (title.Length == 0)
        {
            return null;
        }

        // A folder from the collector is the local shell's own directory, read from the process: exact.
        if (attrs.TryGetValue(AttrKeys.Path, out var collected))
        {
            attrs[AttrKeys.Path] = SignalText.NormalizeFileSystemPath(collected) ?? collected;
        }

        var subject = TitleText.StripConsolePrefix(title);
        if (TitleText.FindUserHost(subject) is var (user, host))
        {
            attrs.TryAdd(AttrKeys.User, user);
            attrs.TryAdd(AttrKeys.Host, host);

            // A remote session: the local folder it was started from says nothing about it.
            attrs.Remove(AttrKeys.Path);
        }

        if (!attrs.ContainsKey(AttrKeys.Path) && TitleText.FindWorkingDirectory(subject) is { } cwd)
        {
            attrs[AttrKeys.Path] = cwd.StartsWith('~') || cwd.StartsWith('/') ? cwd : SignalText.NormalizeFileSystemPath(cwd) ?? cwd;
        }

        string key;
        var display = title;
        if (attrs.TryGetValue(AttrKeys.Host, out var h))
        {
            key = attrs.TryGetValue(AttrKeys.User, out var u) ? $"{u}@{h}" : h;
        }
        else if (attrs.TryGetValue(AttrKeys.Path, out var path))
        {
            // Keyed on the folder. The title is not kept: it changes with every command the shell runs, and the
            // command itself is nothing that should be stored.
            key = path;
            display = path;
        }
        else
        {
            key = title;
        }

        return new Extraction(key, display, attrs);
    }

    private static Extraction? Rdp(RawSignal raw, string process)
    {
        var attrs = CollectorAttributes(raw);
        var stable = Remote.From(attrs);

        var commandLine = Attr(raw, AttrKeys.CommandLine);
        var parsed = commandLine is null ? RemoteTarget.None : CommandLineParser.ParseMstsc(commandLine);
        stable = stable.Fill(parsed.User, parsed.Host, parsed.Port, null);
        var rdpStem = parsed.RdpFile is null ? null : StemOf(parsed.RdpFile);

        var fromTitle = Remote.Empty;
        var title = TitleText.Normalize(raw.Title);
        if (TitleText.RdpTitleSubject(title) is { } subject)
        {
            // "host" or "file - host" (opened from an .rdp file).
            var parts = subject.Split(" - ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0 && CommandLineParser.TrySplitHostPort(parts[^1], out var titleHost, out var titlePort))
            {
                fromTitle = new Remote(null, titleHost, titlePort, null);
            }

            if (parts.Length > 1)
            {
                rdpStem ??= parts[0];
            }
        }

        var target = stable.Host is not null ? stable : stable.Fill(fromTitle.User, fromTitle.Host, fromTitle.Port, null);
        var port = target.Port == 3389 ? null : target.Port;
        if (target.Host is { } host)
        {
            Apply(attrs, target with { Port = port }, rdpStem);
            var display = port is null ? host : $"{host}:{port.Value.ToString(CultureInfo.InvariantCulture)}";
            return new Extraction(display, display, attrs);
        }

        if (rdpStem is not null)
        {
            attrs[AttrKeys.Session] = rdpStem;
            return new Extraction($"rdp:{rdpStem}", rdpStem, attrs);
        }

        return null;
    }

    private static Extraction? Ssh(RawSignal raw, string process)
    {
        var attrs = CollectorAttributes(raw);
        var stable = Remote.From(attrs);

        var commandLine = Attr(raw, AttrKeys.CommandLine);
        if (commandLine is not null)
        {
            var program = CommandLineParser.IsPuttyFamily(process) || CommandLineParser.IsPuttyFamily(CommandLineParser.ProgramOf(commandLine))
                ? CommandLineParser.ParsePuttyFamily(commandLine)
                : CommandLineParser.ParseSsh(commandLine);
            stable = stable.Fill(program.User, program.Host, program.Port, program.Session);
        }

        var fromTitle = Remote.Empty;
        var title = TitleText.Normalize(raw.Title);
        var subject = TitleText.PuttyTitleSubject(title) ?? title;
        if (TitleText.FindUserHost(subject) is var (user, host))
        {
            fromTitle = new Remote(user, host, null, null);
        }
        else if (TitleText.PuttyTitleSubject(title) is { } name)
        {
            fromTitle = CommandLineParser.TrySplitHostPort(name, out var h, out var p) && !name.Contains(' ')
                ? new Remote(null, h, p, null)
                : new Remote(null, null, null, name);
        }

        // The key comes from one basis only (stable values if any, else the title), so it does not flip when a
        // remote shell rewrites the title; title values on top of a stable basis become attributes only.
        var target = stable.Host is not null || stable.Session is not null ? stable : fromTitle;
        var port = target.Port == 22 ? null : target.Port;
        Apply(attrs, target with { Port = port }, target.Session);
        if (!ReferenceEquals(target, fromTitle))
        {
            if (fromTitle.Host is not null && (target.Host is null || SameHost(target.Host, fromTitle.Host)))
            {
                attrs.TryAdd(AttrKeys.Host, fromTitle.Host);
                if (fromTitle.User is not null)
                {
                    attrs.TryAdd(AttrKeys.User, fromTitle.User);
                }
            }

            AddIp(attrs);
        }

        if (target.Host is { } targetHost)
        {
            var key = (target.User is null ? "" : target.User + "@") + targetHost
                + (port is null ? "" : ":" + port.Value.ToString(CultureInfo.InvariantCulture));
            return new Extraction(key, key, attrs);
        }

        if (target.Session is { } session)
        {
            return new Extraction($"session:{session}", session, attrs);
        }

        return null;
    }

    private static Extraction? OfficeDoc(RawSignal raw, string process)
    {
        var attrs = CollectorAttributes(raw);
        attrs.Remove(AttrKeys.Path);
        attrs.Remove(AttrKeys.File);
        attrs.Remove(AttrKeys.Ext);
        if (process.Length > 0)
        {
            attrs.TryAdd(AttrKeys.App, process);
        }

        string? key = null;
        string? file = null;
        var rawPath = Attr(raw, AttrKeys.Path);
        if (rawPath is not null && (rawPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || rawPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            if (Uri.TryCreate(rawPath.Trim(), UriKind.Absolute, out var uri) && SignalText.NormalizeDomain(uri.Host) is { } domain)
            {
                // A cloud document: keep host and path, never the query (it may carry tokens).
                var path = $"{uri.Scheme}://{uri.Host.ToLowerInvariant()}{Uri.UnescapeDataString(uri.AbsolutePath)}";
                attrs[AttrKeys.Path] = path;
                attrs[AttrKeys.Domain] = domain;
                file = SignalText.FileNameOf(Uri.UnescapeDataString(uri.AbsolutePath));
                key = path;
            }
        }
        else if (SignalText.NormalizeFileSystemPath(rawPath) is { } path)
        {
            attrs[AttrKeys.Path] = path;
            AddUnc(attrs, path);
            file = SignalText.FileNameOf(path);
            key = path;
        }

        if (file is null)
        {
            var fromTitle = TitleText.StripOfficeSuffix(TitleText.Clean(raw.Title));
            if (fromTitle.Length > 0 && !TitleText.LooksLikeUrl(fromTitle))
            {
                file = TitleText.Cap(fromTitle, TitleText.MaxLength);
            }
        }

        if (file is null)
        {
            return null;
        }

        attrs[AttrKeys.File] = file;
        if (SignalText.ExtensionOf(file) is { } ext)
        {
            attrs[AttrKeys.Ext] = ext;
        }

        return new Extraction(key ?? $"file:{file}", file, attrs);
    }

    private static Extraction? ExplorerPath(RawSignal raw)
    {
        var attrs = CollectorAttributes(raw);
        var path = SignalText.NormalizeFileSystemPath(Attr(raw, AttrKeys.Path))
            ?? SignalText.NormalizeFileSystemPath(TitleText.StripExplorerSuffix(TitleText.Clean(raw.Title)));
        if (path is null)
        {
            return null; // This PC, Quick access, Recycle Bin, Control Panel, search results, ...
        }

        attrs[AttrKeys.Path] = path;
        attrs.Remove(AttrKeys.Share);
        attrs.Remove(AttrKeys.Host);
        AddUnc(attrs, path);
        return new Extraction(path, path, attrs);
    }

    private static Extraction? Vpn(RawSignal raw)
    {
        var attrs = CollectorAttributes(raw);
        var adapter = TitleText.Normalize(Attr(raw, AttrKeys.Adapter) ?? raw.Title);
        if (adapter.Length == 0)
        {
            return null;
        }

        attrs[AttrKeys.Adapter] = adapter;
        AddIp(attrs);
        return new Extraction(adapter, adapter, attrs);
    }

    private static Extraction? SmbShare(RawSignal raw)
    {
        var attrs = CollectorAttributes(raw);
        var candidate = SignalText.NormalizeFileSystemPath(Attr(raw, AttrKeys.Share))
            ?? SignalText.NormalizeFileSystemPath(Attr(raw, AttrKeys.Path))
            ?? SignalText.NormalizeFileSystemPath(TitleText.Clean(raw.Title));
        var share = SignalText.UncShareOf(candidate);
        if (share is null)
        {
            return null;
        }

        attrs[AttrKeys.Share] = share;
        if (SignalText.NormalizeFileSystemPath(Attr(raw, AttrKeys.Path)) is { } local && !local.StartsWith(@"\\", StringComparison.Ordinal))
        {
            attrs[AttrKeys.Path] = local; // the mapped drive, e.g. "Z:\"
        }
        else
        {
            attrs.Remove(AttrKeys.Path);
        }

        attrs.Remove(AttrKeys.Host);
        AddUnc(attrs, share);
        AddIp(attrs);
        return new Extraction(share, share, attrs);
    }

    // ---------------------------------------------------------------- helpers

    private static void AddUnc(Dictionary<string, string> attrs, string normalizedPath)
    {
        if (SignalText.UncShareOf(normalizedPath) is { } share)
        {
            attrs[AttrKeys.Share] = share;
        }

        if (SignalText.UncHostOf(normalizedPath) is { } host)
        {
            attrs[AttrKeys.Host] = host;
            AddIp(attrs);
        }
    }

    private static void AddIp(Dictionary<string, string> attrs)
    {
        if (attrs.TryGetValue(AttrKeys.Host, out var host) && SignalText.IsIPv4(host))
        {
            attrs.TryAdd(AttrKeys.Ip, host);
        }
    }

    private static void Apply(Dictionary<string, string> attrs, Remote target, string? session)
    {
        Set(attrs, AttrKeys.Host, target.Host);
        Set(attrs, AttrKeys.User, target.User);
        Set(attrs, AttrKeys.Port, target.Port?.ToString(CultureInfo.InvariantCulture));
        if (target.Port is null)
        {
            attrs.Remove(AttrKeys.Port);
        }

        Set(attrs, AttrKeys.Session, session);
        AddIp(attrs);
    }

    private static void Set(Dictionary<string, string> attrs, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            attrs[key] = value.Trim();
        }
    }

    private static bool SameHost(string? a, string? b) =>
        a is not null && b is not null && a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static string StemOf(string file)
    {
        var name = SignalText.FileNameOf(file) ?? file;
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    private static string? Attr(RawSignal raw, string key) =>
        raw.Attributes.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    /// <summary>Collector-provided persistable attributes, trimmed (raw-only keys never pass).</summary>
    private static Dictionary<string, string> CollectorAttributes(RawSignal raw)
    {
        var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in raw.Attributes)
        {
            if (AttrKeys.Persistable.Contains(key) && !string.IsNullOrWhiteSpace(value))
            {
                attrs[key] = TitleText.Clean(value);
            }
        }

        return attrs;
    }

    /// <summary>The final guarantee: only persistable, per-source allowed keys with non-empty, capped values.</summary>
    private static FrozenDictionary<string, string> Finish(SignalSource source, Dictionary<string, string> attrs)
    {
        if (!AllowedKeys.TryGetValue(source, out var allowed))
        {
            return FrozenDictionary<string, string>.Empty;
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in attrs)
        {
            if (AttrKeys.Persistable.Contains(key) && allowed.Contains(key) && !string.IsNullOrWhiteSpace(value))
            {
                result[key] = TitleText.Cap(value.Trim(), MaxAttributeLength);
            }
        }

        return result.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static FrozenSet<string> Set(params string[] keys) => keys.ToFrozenSet(StringComparer.Ordinal);

    private sealed record Extraction(string Key, string DisplayName, Dictionary<string, string> Attributes);

    private sealed record Remote(string? User, string? Host, int? Port, string? Session)
    {
        public static Remote Empty { get; } = new(null, null, null, null);

        public static Remote From(Dictionary<string, string> attrs)
        {
            attrs.TryGetValue(AttrKeys.User, out var user);
            attrs.TryGetValue(AttrKeys.Session, out var session);
            int? port = attrs.TryGetValue(AttrKeys.Port, out var p)
                && int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed is > 0 and <= 65535
                ? parsed
                : null;
            string? host = null;
            if (attrs.TryGetValue(AttrKeys.Host, out var h) && CommandLineParser.TrySplitHostPort(h, out var hostOnly, out var hostPort))
            {
                host = hostOnly;
                port ??= hostPort;
            }
            else if (attrs.TryGetValue(AttrKeys.Ip, out var ip) && SignalText.IsIpLiteral(ip))
            {
                host = ip;
            }

            return new Remote(user, host, port, session);
        }

        /// <summary>Fills only the members that are still missing.</summary>
        public Remote Fill(string? user, string? host, int? port, string? session)
        {
            var newHost = Host ?? host;
            var sameTarget = Host is null || host is null || Host.Equals(host, StringComparison.OrdinalIgnoreCase);
            return new Remote(
                User ?? (sameTarget ? user : null),
                newHost,
                Port ?? (sameTarget ? port : null),
                Session ?? session);
        }
    }
}

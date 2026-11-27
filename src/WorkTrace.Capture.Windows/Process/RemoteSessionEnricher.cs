using System.Collections.Concurrent;
using WorkTrace.Capture.Windows.SystemNative;
using WorkTrace.Capture.Windows.TopLevel;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Processes;

/// <summary>Kind of remote-session client a process is.</summary>
internal enum RemoteKind
{
    None = 0,
    /// <summary>mstsc.</summary>
    Rdp = 1,
    /// <summary>putty, kitty, plink: saved sessions live in the PuTTY (or KiTTY) registry key.</summary>
    PuttyFamily = 2,
    /// <summary>Windows OpenSSH client.</summary>
    OpenSsh = 3,
}

internal static class RemoteKinds
{
    internal static RemoteKind Classify(string processName) => processName switch
    {
        "mstsc" => RemoteKind.Rdp,
        "putty" or "kitty" or "kitty_portable" or "plink" => RemoteKind.PuttyFamily,
        "ssh" => RemoteKind.OpenSsh,
        _ => RemoteKind.None,
    };

    internal static SignalSource SourceOf(RemoteKind kind) => kind == RemoteKind.Rdp ? SignalSource.Rdp : SignalSource.Ssh;

    internal static int PreferredPort(RemoteKind kind) => kind == RemoteKind.Rdp ? 3389 : 22;
}

/// <summary>
/// Builds the attributes of Rdp / Ssh signals: redacted command line, host / user from a referenced .rdp file or
/// a PuTTY saved session, and the remote endpoint from the process's established TCP connections.
/// The command-line-derived part is cached per (PID, start time); the endpoint is read once per call.
/// </summary>
internal sealed class RemoteSessionEnricher
{
    private readonly ProcessInfoCache _processes;
    private readonly Func<string, RdpFileInfo?> _readRdpFile;
    private readonly Func<string, bool, PuttySession?> _findPuttySession;
    private readonly Func<IReadOnlyList<TcpRemote>> _readTcp;
    private readonly ConcurrentDictionary<(int Pid, long Start), (long LastUsed, IReadOnlyDictionary<string, string> Attributes)> _static = new();

    internal RemoteSessionEnricher(ProcessInfoCache processes)
        : this(processes, RdpFile.TryRead, new PuttySessionStore().Find, TcpConnections.GetEstablished)
    {
    }

    internal RemoteSessionEnricher(
        ProcessInfoCache processes,
        Func<string, RdpFileInfo?> readRdpFile,
        Func<string, bool, PuttySession?> findPuttySession,
        Func<IReadOnlyList<TcpRemote>> readTcp)
    {
        _processes = processes;
        _readRdpFile = readRdpFile;
        _findPuttySession = findPuttySession;
        _readTcp = readTcp;
    }

    internal ProcessInfoCache Processes => _processes;

    /// <summary>Attributes per PID. Every requested PID gets an entry (possibly empty).</summary>
    internal Dictionary<int, Dictionary<string, string>> Describe(IReadOnlyList<(ProcessIdentity Process, RemoteKind Kind)> items, CollectBudget budget)
    {
        var result = new Dictionary<int, Dictionary<string, string>>(items.Count);
        if (items.Count == 0)
        {
            return result;
        }

        var commandLines = _processes.GetCommandLines(items.Select(item => item.Process).ToArray(), budget);
        IReadOnlyList<TcpRemote> tcp = budget.Expired ? [] : SafeReadTcp();
        var byPid = tcp.ToLookup(remote => remote.Pid);
        var now = Environment.TickCount64;

        foreach (var (process, kind) in items)
        {
            var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
            var key = (process.Pid, process.StartTime);
            if (_static.TryGetValue(key, out var cached))
            {
                _static[key] = (now, cached.Attributes);
                Copy(cached.Attributes, attributes);
            }
            else if (commandLines.TryGetValue(process.Pid, out var commandLine) && commandLine is not null && !budget.Expired)
            {
                var derived = BuildStaticAttributes(kind, process.Name, commandLine, _readRdpFile, _findPuttySession);
                _static[key] = (now, derived);
                Copy(derived, attributes);
            }

            if (EndpointSelector.Select(byPid[process.Pid].Select(remote => (remote.Address, remote.Port)), RemoteKinds.PreferredPort(kind)) is { } endpoint)
            {
                attributes[AttrKeys.Ip] = endpoint.Ip;
                attributes[AttrKeys.Port] = endpoint.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            result[process.Pid] = attributes;
        }

        Evict(now);
        return result;
    }

    /// <summary>
    /// Attributes derived from an already redacted command line: the command line itself, plus host / user from
    /// a referenced .rdp file (mstsc) or session / host / user from a PuTTY saved session (-load or @name).
    /// </summary>
    internal static IReadOnlyDictionary<string, string> BuildStaticAttributes(
        RemoteKind kind,
        string processName,
        string redactedCommandLine,
        Func<string, RdpFileInfo?> readRdpFile,
        Func<string, bool, PuttySession?> findPuttySession)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (redactedCommandLine.Length > 0)
        {
            attributes[AttrKeys.CommandLine] = redactedCommandLine;
        }

        switch (kind)
        {
            case RemoteKind.Rdp when CommandLineHints.FindRdpFile(redactedCommandLine) is { } rdpPath
                                     && readRdpFile(rdpPath) is { } rdp:
                SetIfPresent(attributes, AttrKeys.Host, rdp.Host);
                SetIfPresent(attributes, AttrKeys.User, rdp.User);
                break;
            case RemoteKind.PuttyFamily when CommandLineHints.FindPuttySession(redactedCommandLine) is { } session:
                attributes[AttrKeys.Session] = session;
                if (findPuttySession(session, processName.StartsWith("kitty", StringComparison.Ordinal)) is { } saved)
                {
                    SetIfPresent(attributes, AttrKeys.Host, saved.Host);
                    SetIfPresent(attributes, AttrKeys.User, saved.User);
                }

                break;
        }

        return attributes;
    }

    private IReadOnlyList<TcpRemote> SafeReadTcp()
    {
        try
        {
            return _readTcp();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ArgumentException)
        {
            return [];
        }
    }

    private void Evict(long now)
    {
        if (_static.Count <= 128)
        {
            return;
        }

        var cutoff = now - (long)TimeSpan.FromMinutes(10).TotalMilliseconds;
        foreach (var (key, value) in _static)
        {
            if (value.LastUsed < cutoff)
            {
                _static.TryRemove(key, out _);
            }
        }
    }

    private static void Copy(IReadOnlyDictionary<string, string> from, Dictionary<string, string> to)
    {
        foreach (var (key, value) in from)
        {
            to[key] = value;
        }
    }

    private static void SetIfPresent(Dictionary<string, string> attributes, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            attributes[key] = value;
        }
    }
}

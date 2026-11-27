using System.Collections.Concurrent;
using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using WorkTrace.Capture.Windows.SystemNative;
using WorkTrace.Core.Privacy;

namespace WorkTrace.Capture.Windows.Processes;

/// <summary>
/// Redacted command lines cached by (PID, process start time), shared by the window and process collectors.
/// The fast path is NtQueryInformationProcess; processes it cannot read are retried once in a single batched WMI
/// query that runs in the background and is bounded by the caller's budget. Failures are cached too, so a process
/// costs at most one lookup over its lifetime. Thread-safe.
/// </summary>
internal sealed class ProcessInfoCache
{
    private static readonly TimeSpan EntryTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MaxWmiWait = TimeSpan.FromSeconds(1.5);
    private const int EvictionThreshold = 256;

    private readonly ConcurrentDictionary<(int Pid, long Start), Entry> _entries = new();
    private readonly ConcurrentDictionary<int, (string Name, long ExpiresAt)> _fallbackNames = new();
    private readonly Func<int, string?> _nativeReader;
    private readonly Func<IReadOnlyCollection<int>, IReadOnlyDictionary<int, string?>> _batchReader;
    private readonly Lock _gate = new();
    private Task? _batchInFlight;

    internal ProcessInfoCache()
        : this(ProcessQuery.TryReadCommandLine, ReadCommandLinesWithWmi)
    {
    }

    /// <param name="nativeReader">Raw command line by PID (null when unreadable).</param>
    /// <param name="batchReader">Raw command lines for several PIDs at once (slow fallback).</param>
    internal ProcessInfoCache(Func<int, string?> nativeReader, Func<IReadOnlyCollection<int>, IReadOnlyDictionary<int, string?>> batchReader)
    {
        _nativeReader = nativeReader;
        _batchReader = batchReader;
    }

    internal int Count => _entries.Count;

    /// <summary>
    /// Image name and start time of a process. When the process cannot be opened (protected or elevated beyond
    /// reach) the name comes from the process list, with start time 0.
    /// </summary>
    internal ProcessIdentity? Identify(int pid)
    {
        if (ProcessQuery.TryGetIdentity(pid, out var identity))
        {
            return identity;
        }

        var now = Environment.TickCount64;
        if (_fallbackNames.TryGetValue(pid, out var cached) && cached.ExpiresAt > now)
        {
            return new ProcessIdentity(pid, 0, cached.Name);
        }

        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            var name = process.ProcessName.ToLowerInvariant();
            _fallbackNames[pid] = (name, now + 60_000);
            return new ProcessIdentity(pid, 0, name);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Redacted command lines for the given processes. A missing key or a null value means "not known (yet)";
    /// an empty string means the process has no readable command line.
    /// </summary>
    internal IReadOnlyDictionary<int, string?> GetCommandLines(IReadOnlyCollection<ProcessIdentity> processes, CollectBudget budget)
    {
        var result = new Dictionary<int, string?>(processes.Count);
        var missing = new List<ProcessIdentity>();
        var now = Environment.TickCount64;

        foreach (var process in processes)
        {
            var key = (process.Pid, process.StartTime);
            if (_entries.TryGetValue(key, out var entry))
            {
                entry.LastUsed = now;
                if (entry.Resolved)
                {
                    result[process.Pid] = entry.CommandLine;
                    continue;
                }
            }

            if (budget.Expired)
            {
                continue;
            }

            var raw = _nativeReader(process.Pid);
            if (raw is not null)
            {
                var redacted = SecretRedactor.RedactCommandLine(raw);
                _entries[key] = new Entry(redacted, resolved: true, now);
                result[process.Pid] = redacted;
            }
            else if (entry is null || !entry.BatchTried)
            {
                missing.Add(process);
            }
        }

        if (missing.Count > 0 && !budget.Expired)
        {
            RunBatch(missing, budget, result);
        }

        Evict(now);
        return result;
    }

    private void RunBatch(List<ProcessIdentity> missing, CollectBudget budget, Dictionary<int, string?> result)
    {
        Task batch;
        lock (_gate)
        {
            if (_batchInFlight is { IsCompleted: false })
            {
                return; // A previous lookup is still running; its results land in the cache when it finishes.
            }

            var now = Environment.TickCount64;
            foreach (var process in missing)
            {
                _entries[(process.Pid, process.StartTime)] = new Entry(null, resolved: false, now) { BatchTried = true };
            }

            var snapshot = missing.ToArray();
            batch = _batchInFlight = Task.Run(() => StoreBatch(snapshot));
        }

        try
        {
            if (!batch.Wait(budget.RemainingUpTo(MaxWmiWait)))
            {
                return;
            }
        }
        catch (AggregateException)
        {
            return;
        }

        foreach (var process in missing)
        {
            if (_entries.TryGetValue((process.Pid, process.StartTime), out var entry) && entry.Resolved)
            {
                result[process.Pid] = entry.CommandLine;
            }
        }
    }

    private void StoreBatch(ProcessIdentity[] processes)
    {
        IReadOnlyDictionary<int, string?> raw;
        try
        {
            raw = _batchReader(processes.Select(process => process.Pid).ToArray());
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            raw = new Dictionary<int, string?>();
        }

        var now = Environment.TickCount64;
        foreach (var process in processes)
        {
            raw.TryGetValue(process.Pid, out var commandLine);
            // Redact the moment the text enters our memory model; unreadable becomes "" (known, nothing to show).
            _entries[(process.Pid, process.StartTime)] = new Entry(SecretRedactor.RedactCommandLine(commandLine), resolved: true, now);
        }
    }

    private void Evict(long now)
    {
        if (_entries.Count <= EvictionThreshold)
        {
            return;
        }

        var cutoff = now - (long)EntryTtl.TotalMilliseconds;
        foreach (var (key, entry) in _entries)
        {
            if (entry.LastUsed < cutoff)
            {
                _entries.TryRemove(key, out _);
            }
        }

        foreach (var (pid, name) in _fallbackNames)
        {
            if (name.ExpiresAt < now)
            {
                _fallbackNames.TryRemove(pid, out _);
            }
        }
    }

    private static IReadOnlyDictionary<int, string?> ReadCommandLinesWithWmi(IReadOnlyCollection<int> pids)
    {
        var result = new Dictionary<int, string?>(pids.Count);
        if (pids.Count == 0)
        {
            return result;
        }

        var where = new StringBuilder();
        foreach (var pid in pids)
        {
            where.Append(where.Length == 0 ? "" : " OR ").Append("ProcessId = ").Append(pid.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        var options = new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(5), ReturnImmediately = true, Rewindable = false };
        using var searcher = new ManagementObjectSearcher(
            new ManagementScope(@"root\cimv2", new ConnectionOptions { Timeout = TimeSpan.FromSeconds(5) }),
            new ObjectQuery($"SELECT ProcessId, CommandLine FROM Win32_Process WHERE {where}"),
            options);
        using var objects = searcher.Get();
        foreach (var item in objects)
        {
            using (item)
            {
                if (item["ProcessId"] is uint pid)
                {
                    // Raw text; the caller redacts it before storing.
                    result[unchecked((int)pid)] = item["CommandLine"] as string;
                }
            }
        }

        return result;
    }

    private sealed class Entry(string? commandLine, bool resolved, long lastUsed)
    {
        public string? CommandLine { get; } = commandLine;

        public bool Resolved { get; } = resolved;

        public bool BatchTried { get; init; }

        public long LastUsed { get; set; } = lastUsed;
    }
}

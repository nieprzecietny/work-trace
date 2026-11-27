using System.Management;
using System.Runtime.InteropServices;
using WorkTrace.Capture.Windows.SystemNative;

namespace WorkTrace.Capture.Windows.Networking;

/// <summary>
/// Best-effort list of active SMB client connections (MSFT_SmbConnection, what Get-SmbConnection shows).
/// Runs in the background; a slow or hung WMI provider never blocks the collector beyond its budget, and at most
/// one query is in flight. Returns the last known result while a query is still running.
/// </summary>
internal sealed class SmbConnectionQuery
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(4);

    private readonly Lock _gate = new();
    private Task<List<(string Server, string Share)>>? _inFlight;
    private List<(string Server, string Share)> _last = [];
    private long _startedAt;

    internal IReadOnlyList<(string Server, string Share)> Query(CollectBudget budget)
    {
        Task<List<(string Server, string Share)>> task;
        lock (_gate)
        {
            if (_inFlight is null)
            {
                _startedAt = Environment.TickCount64;
                _inFlight = Task.Run(Run);
            }

            task = _inFlight;
        }

        try
        {
            if (!task.Wait(budget.RemainingUpTo(MaxWait)))
            {
                lock (_gate)
                {
                    // A provider stuck for minutes no longer vouches for the previous answer.
                    return Environment.TickCount64 - _startedAt < 120_000 ? _last : [];
                }
            }
        }
        catch (AggregateException)
        {
            // Run() swallows ordinary failures; anything else just means "unknown".
        }

        lock (_gate)
        {
            if (ReferenceEquals(_inFlight, task))
            {
                _inFlight = null;
                _last = task.IsCompletedSuccessfully ? task.Result : [];
            }

            return _last;
        }
    }

    private static List<(string Server, string Share)> Run()
    {
        var result = new List<(string Server, string Share)>();
        try
        {
            var scope = new ManagementScope(@"root\Microsoft\Windows\SMB", new ConnectionOptions { Timeout = TimeSpan.FromSeconds(10) });
            var options = new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(10), ReturnImmediately = true, Rewindable = false };
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT ServerName, ShareName FROM MSFT_SmbConnection"), options);
            using var objects = searcher.Get();
            foreach (var item in objects)
            {
                using (item)
                {
                    if (item["ServerName"] is string { Length: > 0 } server && item["ShareName"] is string { Length: > 0 } share)
                    {
                        result.Add((server, share));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Provider missing or access denied: no extra connections.
        }

        return result;
    }
}

using WorkTrace.Core.Abstractions;

namespace WorkTrace.App.Mcp;

public enum McpCallKind
{
    /// <summary>Topics and hours.</summary>
    Read,

    /// <summary>Names of business signals, notes.</summary>
    Details,

    /// <summary>Changed data.</summary>
    Action,
}

/// <summary>One tool call an assistant made.</summary>
/// <param name="Summary">What was asked for and how much came back, in Polish, for the settings page.</param>
/// <param name="Allowed">False when the tool was refused because its switch is off.</param>
public sealed record McpCall(DateTimeOffset AtUtc, string Tool, McpCallKind Kind, string Summary, bool Allowed);

/// <summary>
/// The last tool calls, so the user can see what left the machine. Kept in memory only and shown on the settings
/// page; it never goes to the log file.
/// </summary>
public sealed class McpAuditLog(IClock clock)
{
    public const int Capacity = 100;

    private readonly Lock _sync = new();
    private readonly LinkedList<McpCall> _calls = new();
    private long _total;

    /// <summary>Raised after a call was recorded; may come from any thread.</summary>
    public event EventHandler? Changed;

    /// <summary>Calls since the application started.</summary>
    public long Total
    {
        get
        {
            lock (_sync)
            {
                return _total;
            }
        }
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<McpCall> Recent(int count = Capacity)
    {
        lock (_sync)
        {
            return [.. _calls.Take(count)];
        }
    }

    public void Record(string tool, McpCallKind kind, string summary, bool allowed = true)
    {
        lock (_sync)
        {
            _calls.AddFirst(new McpCall(clock.UtcNow, tool, kind, summary, allowed));
            if (_calls.Count > Capacity)
            {
                _calls.RemoveLast();
            }

            _total++;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}

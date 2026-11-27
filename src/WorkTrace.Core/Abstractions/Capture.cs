using WorkTrace.Core.Model;

namespace WorkTrace.Core.Abstractions;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <param name="ForegroundWindow">Current foreground top-level window; lets a collector prioritise it.</param>
public sealed record CollectContext(DateTimeOffset NowUtc, nint ForegroundWindow);

/// <summary>
/// One source of raw signals. Implementations must be safe to call repeatedly from a background thread,
/// must return within <see cref="Timeout"/> (the host also enforces it), must never throw for an ordinary
/// failure of the observed application (return what is known, or an empty list), and must never log or
/// persist titles, URLs, paths or command lines.
/// Collectors are registered in DI as <c>ICollector</c> by a public static extension method named
/// <c>AddWorkTraceCapture*</c> in the WorkTrace.Capture.Windows assembly.
/// </summary>
public interface ICollector
{
    /// <summary>Stable, unique name: "windows", "browser", "terminal", "office", "explorer", "process", "network".</summary>
    string Name { get; }

    /// <summary>How often the host should call the collector.</summary>
    TimeSpan Interval { get; }

    /// <summary>Upper bound for one <see cref="CollectAsync"/> call.</summary>
    TimeSpan Timeout { get; }

    /// <summary>The complete current set of this collector's signals (not a diff).</summary>
    Task<IReadOnlyList<RawSignal>> CollectAsync(CollectContext context, CancellationToken ct);
}

/// <summary>Cheap foreground-window lookup, called on every capture tick.</summary>
public interface IForegroundProbe
{
    /// <summary>Handle of the foreground top-level window, or 0.</summary>
    nint GetForegroundWindow();
}

/// <summary>User presence: input idle time, lock and suspend.</summary>
public interface ISessionMonitor : IDisposable
{
    /// <summary>Time since the last keyboard or mouse input.</summary>
    TimeSpan IdleTime { get; }

    /// <summary>
    /// Suspended or Locked when applicable, otherwise Idle when <see cref="IdleTime"/> is at least
    /// <paramref name="idleThreshold"/>, otherwise Active. Never returns Paused (the app owns that state).
    /// </summary>
    SessionState GetState(TimeSpan idleThreshold);
}

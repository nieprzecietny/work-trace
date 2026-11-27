using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Presence;

internal static class SessionStateResolver
{
    /// <summary>Suspended, then Locked, then Idle (idle time at or above the threshold), otherwise Active. Never Paused.</summary>
    internal static SessionState Resolve(bool suspended, bool locked, TimeSpan idleTime, TimeSpan idleThreshold)
    {
        if (suspended)
        {
            return SessionState.Suspended;
        }

        if (locked)
        {
            return SessionState.Locked;
        }

        return idleTime >= idleThreshold ? SessionState.Idle : SessionState.Active;
    }
}

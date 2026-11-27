using System.Runtime.InteropServices;

namespace WorkTrace.Capture.Windows.SystemNative;

/// <summary>Input idle time and session lock state of the current Windows session.</summary>
internal static class SessionNative
{
    // WTSINFOEXW { DWORD Level; union (8-byte aligned) { WTSINFOEX_LEVEL1_W { ULONG SessionId; WTS_CONNECTSTATE_CLASS SessionState; LONG SessionFlags; ... } } }
    private const int SessionStateOffset = 12;
    private const int SessionFlagsOffset = 16;
    private const int WtsDisconnected = 4;
    private const int WtsSessionStateLock = 0;
    private const int WtsSessionStateUnlock = 1;

    /// <summary>Time since the last input event in this session, or null when unavailable.</summary>
    internal static TimeSpan? QueryIdleTime()
    {
        var info = new SysUser32.LastInputInfo { CbSize = (uint)Marshal.SizeOf<SysUser32.LastInputInfo>() };
        if (!SysUser32.GetLastInputInfo(ref info))
        {
            return null;
        }

        var elapsed = unchecked((uint)Environment.TickCount - info.DwTime);
        // A last-input stamp slightly ahead of our tick read wraps around; treat it as "just now".
        return elapsed > int.MaxValue ? TimeSpan.Zero : TimeSpan.FromMilliseconds(elapsed);
    }

    /// <summary>True when the session is locked or disconnected, false when unlocked, null when unknown.</summary>
    internal static bool? QueryLocked()
    {
        try
        {
            if (!SysWts.WTSQuerySessionInformation(0, SysWts.CurrentSession, SysWts.WtsSessionInfoEx, out var buffer, out var bytes) || buffer == 0)
            {
                return null;
            }

            try
            {
                if (bytes < SessionFlagsOffset + 4 || Marshal.ReadInt32(buffer) != 1)
                {
                    return null;
                }

                if (Marshal.ReadInt32(buffer, SessionStateOffset) == WtsDisconnected)
                {
                    return true;
                }

                return Marshal.ReadInt32(buffer, SessionFlagsOffset) switch
                {
                    WtsSessionStateLock => true,
                    WtsSessionStateUnlock => false,
                    _ => null,
                };
            }
            finally
            {
                SysWts.WTSFreeMemory(buffer);
            }
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }
}

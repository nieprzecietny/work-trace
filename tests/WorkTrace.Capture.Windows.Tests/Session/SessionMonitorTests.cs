using Microsoft.Win32;
using WorkTrace.Capture.Windows.Presence;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Tests.Presence;

public class SessionMonitorTests
{
    private static readonly TimeSpan Threshold = TimeSpan.FromMinutes(5);

    [Theory]
    [InlineData(false, false, 10, SessionState.Active)]
    [InlineData(false, false, 300, SessionState.Idle)]
    [InlineData(false, true, 10, SessionState.Locked)]
    [InlineData(true, true, 999, SessionState.Suspended)]
    [InlineData(true, false, 0, SessionState.Suspended)]
    public void Resolver_priorities(bool suspended, bool locked, int idleSeconds, SessionState expected)
    {
        Assert.Equal(expected, SessionStateResolver.Resolve(suspended, locked, TimeSpan.FromSeconds(idleSeconds), Threshold));
    }

    [Fact]
    public void Initial_state_comes_from_the_session_query()
    {
        using var unlocked = new SessionMonitor(() => false, () => TimeSpan.FromSeconds(1), subscribe: false);
        using var locked = new SessionMonitor(() => true, () => TimeSpan.FromSeconds(1), subscribe: false);
        using var unknown = new SessionMonitor(() => null, () => TimeSpan.FromSeconds(1), subscribe: false);

        Assert.Equal(SessionState.Active, unlocked.GetState(Threshold));
        Assert.Equal(SessionState.Locked, locked.GetState(Threshold));
        Assert.Equal(SessionState.Active, unknown.GetState(Threshold));
    }

    [Fact]
    public void Lock_and_unlock_notifications()
    {
        using var monitor = new SessionMonitor(() => false, () => TimeSpan.Zero, subscribe: false);

        monitor.OnSessionSwitch(SessionSwitchReason.SessionLock);
        Assert.Equal(SessionState.Locked, monitor.GetState(Threshold));

        monitor.OnSessionSwitch(SessionSwitchReason.SessionUnlock);
        Assert.Equal(SessionState.Active, monitor.GetState(Threshold));

        monitor.OnSessionSwitch(SessionSwitchReason.RemoteDisconnect);
        Assert.True(monitor.IsLocked);
    }

    [Fact]
    public void Reconnect_asks_the_session()
    {
        var lockedNow = true;
        using var monitor = new SessionMonitor(() => lockedNow, () => TimeSpan.Zero, subscribe: false);

        lockedNow = false;
        monitor.OnSessionSwitch(SessionSwitchReason.ConsoleConnect);

        Assert.False(monitor.IsLocked);
    }

    [Fact]
    public void Suspend_and_resume()
    {
        using var monitor = new SessionMonitor(() => false, () => TimeSpan.Zero, subscribe: false);

        monitor.OnPowerModeChanged(PowerModes.Suspend);
        Assert.Equal(SessionState.Suspended, monitor.GetState(Threshold));

        monitor.OnPowerModeChanged(PowerModes.Resume);
        Assert.Equal(SessionState.Active, monitor.GetState(Threshold));
    }

    [Fact]
    public void Idle_time_drives_idle_state_and_unknown_idle_is_zero()
    {
        TimeSpan? idle = TimeSpan.FromMinutes(6);
        using var monitor = new SessionMonitor(() => false, () => idle, subscribe: false);

        Assert.Equal(SessionState.Idle, monitor.GetState(Threshold));

        idle = null;
        Assert.Equal(TimeSpan.Zero, monitor.IdleTime);
        Assert.Equal(SessionState.Active, monitor.GetState(Threshold));
    }
}

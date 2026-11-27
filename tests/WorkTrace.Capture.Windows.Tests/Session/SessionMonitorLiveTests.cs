using WorkTrace.Capture.Windows.Presence;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Tests.Presence;

[Trait("Category", "Live")]
public class SessionMonitorLiveTests
{
    [Fact]
    public void Reports_a_presence_state()
    {
        using var monitor = new SessionMonitor();

        Assert.True(monitor.IdleTime >= TimeSpan.Zero);
        Assert.NotEqual(SessionState.Paused, monitor.GetState(TimeSpan.FromMinutes(5)));
    }
}

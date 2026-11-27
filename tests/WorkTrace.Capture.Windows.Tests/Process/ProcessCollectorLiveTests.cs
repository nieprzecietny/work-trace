using WorkTrace.Capture.Windows.Processes;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Tests.Processes;

[Trait("Category", "Live")]
public class ProcessCollectorLiveTests
{
    [Fact]
    public async Task Reports_only_windowless_ssh_processes()
    {
        var collector = new ProcessCollector();

        var signals = await collector.CollectAsync(new CollectContext(DateTimeOffset.UtcNow, 0), CancellationToken.None);

        Assert.All(signals, signal =>
        {
            Assert.Equal(SignalSource.Ssh, signal.Source);
            Assert.Equal(0, signal.WindowHandle);
            Assert.Contains(signal.Process, new[] { "ssh", "plink" });
        });
    }
}

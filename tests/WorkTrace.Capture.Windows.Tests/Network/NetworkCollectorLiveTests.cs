using System.Diagnostics;
using WorkTrace.Capture.Windows.Networking;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Tests.Networking;

[Trait("Category", "Live")]
public class NetworkCollectorLiveTests
{
    [Fact]
    public async Task Reports_context_signals_within_the_timeout()
    {
        var collector = new NetworkCollector();
        var watch = Stopwatch.StartNew();

        var signals = await collector.CollectAsync(new CollectContext(DateTimeOffset.UtcNow, 0), CancellationToken.None);

        Assert.True(watch.Elapsed < collector.Timeout);
        Assert.All(signals, signal =>
        {
            Assert.True(SignalSpecificity.IsContextOnly(signal.Source));
            Assert.Equal(0, signal.WindowHandle);
            Assert.True(signal.Attributes.ContainsKey(signal.Source == SignalSource.Vpn ? AttrKeys.Adapter : AttrKeys.Share));
        });
    }
}

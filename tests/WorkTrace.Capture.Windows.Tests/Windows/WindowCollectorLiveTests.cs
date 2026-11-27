using System.Diagnostics;
using WorkTrace.Capture.Windows.TopLevel;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Tests.TopLevel;

/// <summary>Live checks on the real desktop: counts, types and timing only; never titles or attribute values.</summary>
[Trait("Category", "Live")]
public class WindowCollectorLiveTests
{
    [Fact]
    public void Foreground_probe_does_not_throw()
    {
        var probe = new ForegroundProbe();

        Assert.Null(Record.Exception(() => probe.GetForegroundWindow()));
    }

    [Fact]
    public async Task Reports_windows_within_the_timeout()
    {
        var collector = new WindowCollector();
        var context = new CollectContext(DateTimeOffset.UtcNow, new ForegroundProbe().GetForegroundWindow());
        var watch = Stopwatch.StartNew();

        var signals = await collector.CollectAsync(context, CancellationToken.None);

        Assert.True(watch.Elapsed < collector.Timeout);
        Assert.NotEmpty(signals);
        Assert.All(signals, signal => Assert.Contains(signal.Source, new[] { SignalSource.Window, SignalSource.Rdp, SignalSource.Ssh }));
        Assert.All(signals, signal => Assert.NotEqual(0, signal.WindowHandle));
        Assert.All(signals, signal => Assert.True(signal.Attributes.ContainsKey(AttrKeys.WindowClass)));
        Assert.All(signals.Where(signal => signal.Source != SignalSource.Window), remote =>
            Assert.Contains(signals, window => window.Source == SignalSource.Window && window.WindowHandle == remote.WindowHandle));
    }

    [Fact]
    public async Task Cancelled_collect_returns_instead_of_throwing()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var signals = await new WindowCollector().CollectAsync(new CollectContext(DateTimeOffset.UtcNow, 0), cts.Token);

        Assert.NotNull(signals);
    }
}

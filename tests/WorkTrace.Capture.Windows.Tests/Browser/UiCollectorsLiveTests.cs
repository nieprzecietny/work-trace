using Microsoft.Extensions.DependencyInjection;
using WorkTrace.Capture.Windows.Browser;
using WorkTrace.Capture.Windows.Explorer;
using WorkTrace.Capture.Windows.Office;
using WorkTrace.Capture.Windows.Terminal;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Tests.Browser;

/// <summary>Live checks against the real desktop: counts and types only, never content.</summary>
[Trait("Category", "Live")]
public class UiCollectorsLiveTests
{
    private static CollectContext Context => new(DateTimeOffset.UtcNow, 0);

    [Fact]
    public async Task Browser_TabsAreTiedToWindows_PrivateWindowsCarryNoContent()
    {
        using var collector = new BrowserCollector();

        var first = await collector.CollectAsync(Context, CancellationToken.None).WaitAsync(collector.Timeout + TimeSpan.FromSeconds(1));
        var second = await collector.CollectAsync(Context, CancellationToken.None).WaitAsync(collector.Timeout + TimeSpan.FromSeconds(1));

        foreach (var signals in new[] { first, second })
        {
            Assert.All(signals, signal =>
            {
                Assert.Equal(SignalSource.BrowserTab, signal.Source);
                Assert.NotEqual((nint)0, signal.WindowHandle);
            });
            Assert.All(signals.Where(signal => signal.IsPrivateWindow), signal =>
            {
                Assert.Equal("", signal.Title);
                Assert.Empty(signal.Attributes);
            });
            Assert.All(signals.Where(signal => !signal.IsActiveInWindow), signal => Assert.False(signal.Attributes.ContainsKey(AttrKeys.Url)));
            Assert.All(signals.GroupBy(signal => signal.WindowHandle), group => Assert.Equal(1, group.Count(signal => signal.IsActiveInWindow)));
        }
    }

    [Fact]
    public async Task Terminal_OneActivePerWindow()
    {
        using var collector = new TerminalCollector();

        var signals = await collector.CollectAsync(Context, CancellationToken.None).WaitAsync(collector.Timeout + TimeSpan.FromSeconds(1));

        Assert.All(signals, signal => Assert.Equal(SignalSource.TerminalTab, signal.Source));
        Assert.All(signals.GroupBy(signal => signal.WindowHandle), group => Assert.True(group.Count(signal => signal.IsActiveInWindow) <= 1));
    }

    [Fact]
    public async Task Office_SignalsAreDocuments()
    {
        using var collector = new OfficeCollector();

        var signals = await collector.CollectAsync(Context, CancellationToken.None).WaitAsync(collector.Timeout + TimeSpan.FromSeconds(1));

        Assert.All(signals, signal =>
        {
            Assert.Equal(SignalSource.OfficeDoc, signal.Source);
            Assert.True(signal.Attributes.ContainsKey(AttrKeys.File));
        });
    }
}

public class UiCaptureRegistrationTests
{
    [Fact]
    public void Registration_AddsFourCollectorSingletons()
    {
        var services = new ServiceCollection().AddWorkTraceCaptureUi();

        var collectors = services.Where(descriptor => descriptor.ServiceType == typeof(ICollector)).ToList();

        Assert.Equal(4, collectors.Count);
        Assert.All(collectors, descriptor => Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime));
        Assert.Equal(
            [typeof(BrowserCollector), typeof(ExplorerCollector), typeof(OfficeCollector), typeof(TerminalCollector)],
            collectors.Select(descriptor => descriptor.ImplementationType!).OrderBy(type => type.Name).ToArray());
        Assert.Equal(
            ["browser", "explorer", "office", "terminal"],
            new ICollector[] { new BrowserCollector(), new ExplorerCollector(), new OfficeCollector(), new TerminalCollector() }
                .Select(collector => collector.Name).Order().ToArray());
    }
}

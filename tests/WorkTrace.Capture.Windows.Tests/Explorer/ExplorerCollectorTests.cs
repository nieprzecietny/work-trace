using WorkTrace.Capture.Windows.Explorer;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using static WorkTrace.Capture.Windows.Explorer.ExplorerCollector;

namespace WorkTrace.Capture.Windows.Tests.Explorer;

public class ExplorerCollectorTests
{
    private static (string, string) Describe(nint root) => ("explorer", root == 1 ? "Reports" : "Acme");

    [Fact]
    public void BuildSignals_OneActivePerWindow_VisibleTabWins()
    {
        ExplorerTab[] tabs =
        [
            new(1, @"C:\Clients\Acme", IsTabWindow: true, Visible: false),
            new(1, @"\\fileserver\globex\Reports", IsTabWindow: true, Visible: true),
            new(2, @"C:\Clients\Acme", IsTabWindow: false),
        ];

        var signals = BuildSignals(tabs, Describe);

        Assert.Equal(3, signals.Count);
        Assert.All(signals, signal => Assert.Equal(SignalSource.ExplorerPath, signal.Source));
        Assert.True(signals[1].IsActiveInWindow);
        Assert.False(signals[0].IsActiveInWindow);
        Assert.True(signals[2].IsActiveInWindow);
        Assert.Equal(@"\\fileserver\globex", signals[1].Attributes[AttrKeys.Share]);
        Assert.Equal(@"\\fileserver\globex\Reports", signals[1].Attributes[AttrKeys.Path]);
        Assert.False(signals[0].Attributes.ContainsKey(AttrKeys.Share));
    }

    [Fact]
    public void BuildSignals_FallsBackToZOrderThenTitle()
    {
        ExplorerTab[] zOrder =
        [
            new(1, @"C:\Clients\Acme", IsTabWindow: true, Visible: true),
            new(1, @"C:\Clients\Globex", IsTabWindow: true, Visible: true, FirstInZOrder: true),
        ];
        Assert.True(BuildSignals(zOrder, Describe)[1].IsActiveInWindow);

        ExplorerTab[] byTitle = [new(1, @"C:\Clients\Acme"), new(1, @"C:\Clients\Reports")];
        var signals = BuildSignals(byTitle, Describe);
        Assert.Equal(1, signals.Count(signal => signal.IsActiveInWindow));
        Assert.True(signals[1].IsActiveInWindow);
    }

    [Theory]
    [InlineData(@"C:\Clients\Acme", "Acme")]
    [InlineData(@"C:\Clients\Acme\", "Acme")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"\\fileserver\globex", "globex")]
    public void FolderName(string path, string expected) => Assert.Equal(expected, ExplorerCollector.FolderName(path));

    [Fact]
    [Trait("Category", "Live")]
    public async Task Live_ReturnsPathsWithOneActivePerWindow()
    {
        using var collector = new ExplorerCollector();

        var signals = await collector.CollectAsync(new CollectContext(DateTimeOffset.UtcNow, 0), CancellationToken.None);

        Assert.All(signals, signal =>
        {
            Assert.Equal(SignalSource.ExplorerPath, signal.Source);
            Assert.NotEqual((nint)0, signal.WindowHandle);
            Assert.True(signal.Attributes.ContainsKey(AttrKeys.Path));
        });
        Assert.All(signals.GroupBy(signal => signal.WindowHandle), group => Assert.Equal(1, group.Count(signal => signal.IsActiveInWindow)));
    }
}

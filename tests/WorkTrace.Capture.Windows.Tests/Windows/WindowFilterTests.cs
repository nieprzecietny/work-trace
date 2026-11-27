using WorkTrace.Capture.Windows.TopLevel;

namespace WorkTrace.Capture.Windows.Tests.TopLevel;

public class WindowFilterTests
{
    private const int ToolWindow = 0x80;
    private const int AppWindow = 0x40000;

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(ToolWindow, false, false)]
    [InlineData(ToolWindow | AppWindow, false, false)]
    [InlineData(0, true, false)]
    [InlineData(AppWindow, true, true)]
    public void Style_filter(int exStyle, bool hasVisibleOwner, bool expected)
    {
        Assert.Equal(expected, TopLevelWindowEnumerator.PassesStyleFilter(exStyle, hasVisibleOwner));
    }
}

using FlaUI.UIA3;

namespace WorkTrace.Capture.Windows.Tests;

/// <summary>
/// Proves that UI Automation through FlaUI works on this target framework.
/// Live tests touch the real desktop: they may only assert on counts and types, never read or print content.
/// </summary>
public class UiaSmokeTests
{
    [Fact]
    [Trait("Category", "Live")]
    public void Desktop_IsReachable()
    {
        using var automation = new UIA3Automation();
        var desktop = automation.GetDesktop();

        var children = desktop.FindAllChildren();

        Assert.NotNull(desktop);
        Assert.True(children.Length >= 0);
    }
}

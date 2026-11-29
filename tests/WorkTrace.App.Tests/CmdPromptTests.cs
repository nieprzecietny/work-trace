using WorkTrace.App.Services;

namespace WorkTrace.App.Tests;

public class CmdPromptTests
{
    private const string Prefix = @"$E]0;$P$G$E\";

    [Theory]
    [InlineData(null, Prefix + "$P$G")]
    [InlineData("", Prefix + "$P$G")]
    [InlineData("$P$G", Prefix + "$P$G")]
    [InlineData("$T $P$G", Prefix + "$T $P$G")]
    public void Enable_puts_the_title_sequence_in_front_and_keeps_a_custom_prompt(string? current, string expected) =>
        Assert.Equal(expected, CmdPrompt.Enable(current));

    [Fact]
    public void Enable_twice_changes_nothing()
    {
        var once = CmdPrompt.Enable("$T $P$G");

        Assert.Equal(once, CmdPrompt.Enable(once));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(Prefix + "$P$G", null)]
    [InlineData(Prefix + "$T $P$G", "$T $P$G")]
    [InlineData("$T $P$G", "$T $P$G")]
    public void Disable_restores_what_was_there_before(string? current, string? expected) =>
        Assert.Equal(expected, CmdPrompt.Disable(current));

    [Theory]
    [InlineData(null, false)]
    [InlineData("$P$G", false)]
    [InlineData(Prefix + "$P$G", true)]
    [InlineData(@"$e]0;$p$g$e\$p$g", true)]
    public void IsEnabled_recognises_the_sequence(string? current, bool expected) =>
        Assert.Equal(expected, CmdPrompt.IsEnabled(current));

    [Fact]
    public void The_switch_used_in_demo_and_tests_never_touches_the_registry()
    {
        var setup = new NoOpConsoleTitleSetup();

        setup.SetEnabled(true);

        Assert.True(setup.IsEnabled);
    }
}

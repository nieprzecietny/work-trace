using WorkTrace.App.Services;

namespace WorkTrace.App.Tests;

/// <summary>
/// The Store (MSIX) build: registry switches must not write anything, because HKCU writes are virtualized inside a
/// package. Only the packaged branch is exercised here; the unpackaged one would touch the real registry.
/// </summary>
public class PackagedModeTests
{
    private sealed class FakePackage(bool isPackaged) : IPackageInfo
    {
        public bool IsPackaged { get; } = isPackaged;
    }

    private static readonly IPackageInfo Packaged = new FakePackage(true);

    [Fact]
    public void Autostart_is_off_and_ignores_changes_when_packaged()
    {
        var autostart = new RegistryAutostart(Packaged);

        autostart.SetEnabled(true);

        Assert.False(autostart.IsEnabled);
    }

    [Fact]
    public void Console_title_switch_is_off_and_ignores_changes_when_packaged()
    {
        var setup = new RegistryConsoleTitleSetup(Packaged);

        setup.SetEnabled(true);

        Assert.False(setup.IsEnabled);
    }

    [Theory]
    [InlineData(null, @"setx PROMPT ""$E]0;$P$G$E\$P$G""")]
    [InlineData("$T $P$G", @"setx PROMPT ""$E]0;$P$G$E\$T $P$G""")]
    [InlineData(@"$E]0;$P$G$E\$P$G", @"setx PROMPT ""$E]0;$P$G$E\$P$G""")]
    public void Setx_command_turns_the_title_on_and_keeps_a_custom_prompt(string? current, string expected) =>
        Assert.Equal(expected, PackagedNotes.SetxCommand(current));

    [Theory]
    [InlineData("say \"hi\" $G")]
    [InlineData("%USERNAME% $G")]
    [InlineData(@"$P\")]
    public void Setx_command_falls_back_to_the_default_prompt_when_the_current_one_cannot_be_quoted(string current) =>
        Assert.Equal(@"setx PROMPT ""$E]0;$P$G$E\$P$G""", PackagedNotes.SetxCommand(current));

    [Fact]
    public void Setx_command_is_built_from_the_same_constants_as_the_switch() =>
        Assert.Contains(CmdPrompt.TitlePrefix + CmdPrompt.DefaultPrompt, PackagedNotes.SetxCommand(null), StringComparison.Ordinal);

    [Fact]
    public void Autostart_note_points_to_the_startup_apps_page() =>
        Assert.Equal("ms-settings:startupapps", PackagedNotes.StartupAppsUri);

    [Fact]
    public void Real_detection_says_not_packaged_for_the_test_host() =>
        Assert.False(new Kernel32PackageInfo().IsPackaged);
}

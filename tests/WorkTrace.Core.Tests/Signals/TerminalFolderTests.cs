using WorkTrace.Core.Model;
using static WorkTrace.Core.Tests.Signals.NormalizerKit;

namespace WorkTrace.Core.Tests.Signals;

/// <summary>
/// A console is told apart by the folder it works in: either the collector read it from the shell process, or
/// the prompt writes it into the title ("D:\Klienci\acme>").
/// </summary>
public sealed class TerminalFolderTests
{
    private const string Folder = @"D:\Klienci\acme\portal";
    private const string CmdTitle = @"C:\WINDOWS\system32\cmd.exe";

    [Fact]
    public void A_cmd_tab_is_keyed_and_named_by_the_folder_from_the_collector()
    {
        var signal = Normalize(Raw(SignalSource.TerminalTab, "cmd", CmdTitle, (AttrKeys.Path, Folder + @"\")));

        Assert.Equal(Folder, signal.Attr(AttrKeys.Path));
        Assert.Equal(Folder.ToLowerInvariant(), signal.Identity.Key);
        Assert.Equal(Folder, signal.DisplayName);
        Assert.Equal(PrivacyClass.Business, signal.Privacy);
    }

    [Fact]
    public void A_running_command_changes_neither_the_identity_nor_the_name_and_is_not_stored()
    {
        var idle = Normalize(Raw(SignalSource.TerminalTab, "cmd", CmdTitle, (AttrKeys.Path, Folder)));
        var busy = Normalize(Raw(SignalSource.TerminalTab, "cmd", CmdTitle + " - robocopy backup-zrodlo backup-cel /MIR", (AttrKeys.Path, Folder)));

        Assert.Equal(idle.Identity, busy.Identity);
        Assert.Equal(idle.DisplayName, busy.DisplayName);
        AssertNoTrace(busy, "robocopy");
        AssertNoTrace(busy, "backup-zrodlo");
    }

    [Fact]
    public void Two_cmd_tabs_in_different_folders_are_different_signals()
    {
        var acme = Normalize(Raw(SignalSource.TerminalTab, "cmd", CmdTitle, (AttrKeys.Path, @"D:\Klienci\acme")));
        var globex = Normalize(Raw(SignalSource.TerminalTab, "cmd", CmdTitle, (AttrKeys.Path, @"D:\Klienci\globex")));

        Assert.NotEqual(acme.Identity, globex.Identity);
    }

    [Fact]
    public void A_remote_session_started_from_a_local_folder_is_keyed_by_the_host_not_the_folder()
    {
        var signal = Normalize(Raw(SignalSource.TerminalTab, "cmd", CmdTitle + " - ssh admin@fw01.acme.example", (AttrKeys.Path, Folder)));

        Assert.Equal("admin@fw01.acme.example", signal.Identity.Key);
        Assert.Equal("fw01.acme.example", signal.Attr(AttrKeys.Host));
        Assert.Null(signal.Attr(AttrKeys.Path));
    }

    [Theory]
    [InlineData(@"D:\Klienci\acme>")]
    [InlineData(@"D:\Klienci\acme> - ping srv-acme-01")]
    [InlineData(@"Administrator: D:\Klienci\acme>")]
    [InlineData(@"D:\Klienci\acme> - type C:\Temp\notatki.txt")]
    public void A_prompt_that_writes_the_folder_into_the_title_gives_the_same_signal(string title)
    {
        var signal = Normalize(Raw(SignalSource.TerminalTab, "windowsterminal", title));

        Assert.Equal(@"D:\Klienci\acme", signal.Attr(AttrKeys.Path));
        Assert.Equal(@"d:\klienci\acme", signal.Identity.Key);
        Assert.Equal(@"D:\Klienci\acme", signal.DisplayName);
        AssertNoTrace(signal, "ping");
        AssertNoTrace(signal, "notatki");
    }
}

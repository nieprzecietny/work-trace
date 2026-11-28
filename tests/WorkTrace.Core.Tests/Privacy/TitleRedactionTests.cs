using WorkTrace.Core.Model;
using WorkTrace.Core.Tests.Signals;

namespace WorkTrace.Core.Tests.Privacy;

/// <summary>
/// A console or terminal title can be the running command line. Credentials in it must never reach the
/// persisted signal, whatever the source that carries the title.
/// </summary>
public class TitleRedactionTests
{
    private const string Secret = "Hunter2Secret";

    [Theory]
    [InlineData(SignalSource.TerminalTab, "cmd", @"C:\Windows\system32\cmd.exe - mysql -u root -pHunter2Secret acme_db")]
    [InlineData(SignalSource.TerminalTab, "windowsterminal", "plink -pw Hunter2Secret admin@fw01.acme.example")]
    [InlineData(SignalSource.TerminalTab, "powershell", "Administrator: Windows PowerShell - sshpass -p Hunter2Secret ssh admin@fw01.acme.example")]
    [InlineData(SignalSource.Window, "windowsterminal", "sqlcmd -S db01.acme.example -U sa -P Hunter2Secret")]
    [InlineData(SignalSource.Window, "cmd", @"C:\Windows\system32\cmd.exe - net use Z: \\fs01.acme.example\projekty Hunter2Secret /user:acme\admin")]
    [InlineData(SignalSource.Window, "conhost", "curl -u admin:Hunter2Secret https://portal.acme.example/api")]
    [InlineData(SignalSource.Window, "notepad", "deploy --db-password=Hunter2Secret - Notatnik")]
    public void Credentials_in_a_title_never_reach_the_signal(SignalSource source, string process, string title)
    {
        var signal = NormalizerKit.Normalize(NormalizerKit.Raw(source, process, title));

        NormalizerKit.AssertNoTrace(signal, Secret);
    }

    [Fact]
    public void The_host_in_a_console_command_line_is_still_extracted()
    {
        var signal = NormalizerKit.Normalize(NormalizerKit.Raw(
            SignalSource.TerminalTab, "cmd", @"C:\Windows\system32\cmd.exe - ssh admin@fw01.acme.example mysql -u root -pHunter2Secret acme_db"));

        Assert.Equal("fw01.acme.example", signal.Attr(AttrKeys.Host));
        Assert.Equal("admin", signal.Attr(AttrKeys.User));
        NormalizerKit.AssertNoTrace(signal, Secret);
    }

    [Fact]
    public void A_title_without_credentials_is_left_alone()
    {
        var signal = NormalizerKit.Normalize(NormalizerKit.Raw(SignalSource.Window, "kicad", "sterownik-plc.kicad_pro - KiCad"));

        Assert.Contains("sterownik-plc", signal.DisplayName, StringComparison.OrdinalIgnoreCase);
    }
}

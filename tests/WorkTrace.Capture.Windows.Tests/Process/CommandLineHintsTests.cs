using WorkTrace.Capture.Windows.Processes;

namespace WorkTrace.Capture.Windows.Tests.Processes;

public class CommandLineHintsTests
{
    [Fact]
    public void Split_follows_windows_quoting()
    {
        var tokens = CommandLineHints.Split("""
            "C:\Program Files\PuTTY\putty.exe" -load "Acme Prod" a\\"b c" d\"e
            """);

        Assert.Equal([@"C:\Program Files\PuTTY\putty.exe", "-load", "Acme Prod", @"a\b c", "d\"e"], tokens);
    }

    [Theory]
    [InlineData("""mstsc.exe "C:\Users\jdoe\Documents\Acme Prod.rdp" """, @"C:\Users\jdoe\Documents\Acme Prod.rdp")]
    [InlineData(@"C:\Windows\system32\mstsc.exe D:\rdp\globex.RDP /f", @"D:\rdp\globex.RDP")]
    [InlineData("mstsc.exe /v:ts01.acme.example", null)]
    [InlineData("mstsc.rdp", null)]
    [InlineData("", null)]
    public void Finds_rdp_file(string commandLine, string? expected)
    {
        Assert.Equal(expected, CommandLineHints.FindRdpFile(commandLine));
    }

    [Theory]
    [InlineData("""putty.exe -load "Acme Prod" """, "Acme Prod")]
    [InlineData("plink.exe -batch -load globex-db -pw *** uptime", "globex-db")]
    [InlineData("kitty.exe -LOAD acme", "acme")]
    [InlineData("putty.exe @Acme Prod  ", "Acme Prod")]
    [InlineData(@"""C:\Tools\putty.exe"" @globex ""quoted"" ", "globex \"quoted\"")]
    [InlineData("putty.exe -ssh jdoe@ssh.acme.example", null)]
    [InlineData("putty.exe -load", null)]
    [InlineData("putty.exe @", null)]
    public void Finds_putty_session(string commandLine, string? expected)
    {
        Assert.Equal(expected, CommandLineHints.FindPuttySession(commandLine));
    }
}

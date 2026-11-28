using WorkTrace.Capture.Windows.Terminal;
using WorkTrace.Capture.Windows.Uia;

namespace WorkTrace.Capture.Windows.Tests.Terminal;

public class TerminalCollectorTests
{
    private static readonly ProcessTable Processes = ProcessTable.From(
    [
        new ProcessEntry(10, 1, "explorer"),
        new ProcessEntry(20, 10, "pwsh"),
        new ProcessEntry(21, 20, "conhost"),
        new ProcessEntry(31, 999, "conhost"),
    ]);

    [Fact]
    public void ConsoleProcessName_ReportsTheShellBehindConhost()
    {
        var window = new TopLevelWindow(1, TerminalCollector.ConsoleClass, "acme build", 21, "conhost");
        Assert.Equal("pwsh", TerminalCollector.ConsoleProcessName(window, Processes));
    }

    [Fact]
    public void ConsoleProcessName_KeepsOwnerWhenParentUnknown()
    {
        Assert.Equal("conhost", TerminalCollector.ConsoleProcessName(new TopLevelWindow(1, TerminalCollector.ConsoleClass, "x", 31, "conhost"), Processes));
        Assert.Equal("cmd", TerminalCollector.ConsoleProcessName(new TopLevelWindow(1, TerminalCollector.ConsoleClass, "x", 40, "cmd"), Processes));
        Assert.Equal("conhost", TerminalCollector.ConsoleProcessName(new TopLevelWindow(1, TerminalCollector.ConsoleClass, "x", 41, ""), Processes));
    }

    [Theory]
    [InlineData("WINWORD.EXE", "winword")]
    [InlineData("msedge.exe", "msedge")]
    [InlineData("WindowsTerminal", "windowsterminal")]
    public void NormalizeName(string executable, string expected) => Assert.Equal(expected, ProcessTable.NormalizeName(executable));
}

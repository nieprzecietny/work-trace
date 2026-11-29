using System.Diagnostics;
using WorkTrace.Capture.Windows.Terminal;
using WorkTrace.Capture.Windows.Uia;

namespace WorkTrace.Capture.Windows.Tests.Terminal;

public class WorkingDirectoryTests
{
    private static readonly ProcessEntry Terminal = new(100, 1, "windowsterminal");

    [Theory]
    [InlineData(@"D:\work\acme\", @"D:\work\acme")]
    [InlineData(@"D:\work\acme", @"D:\work\acme")]
    [InlineData(@"D:\", @"D:\")]
    [InlineData(@"\\fs01\projekty\acme\", @"\\fs01\projekty\acme")]
    [InlineData(@"\\?\D:\work\acme\", @"D:\work\acme")]
    [InlineData(@"\\?\UNC\fs01\projekty\", @"\\fs01\projekty")]
    public void Normalize_trims_the_trailing_separator(string raw, string expected) =>
        Assert.Equal(expected, ProcessWorkingDirectory.Normalize(raw));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("work\\acme")]
    public void Normalize_rejects_what_is_not_a_rooted_path(string raw) =>
        Assert.Null(ProcessWorkingDirectory.Normalize(raw));

    [Theory]
    [InlineData(@"D:\work\acme", true)]
    [InlineData(@"C:\Users\jan\projekty", true)]
    [InlineData(@"\\fs01\projekty\acme", true)]
    [InlineData(@"C:\", false)]
    [InlineData(@"C:\Users\jan", false)]
    [InlineData(@"c:\users\JAN", false)]
    [InlineData(@"C:\Windows", false)]
    [InlineData(@"C:\WINDOWS\system32", false)]
    public void Only_folders_that_say_something_are_reported(string directory, bool informative) =>
        Assert.Equal(informative, ProcessWorkingDirectory.IsInformative(directory, @"C:\Users\jan", @"C:\Windows"));

    [Fact]
    public void Only_cmd_reports_its_folder()
    {
        static string? Read(int processId) => @"D:\work\acme";

        Assert.Equal(@"D:\work\acme", TerminalCollector.WorkingDirectoryOf(new ProcessEntry(7, 1, "cmd"), Read));
        Assert.Null(TerminalCollector.WorkingDirectoryOf(new ProcessEntry(7, 1, "powershell"), Read));
        Assert.Null(TerminalCollector.WorkingDirectoryOf(new ProcessEntry(7, 1, "pwsh"), Read));
        Assert.Null(TerminalCollector.WorkingDirectoryOf(new ProcessEntry(7, 1, "cmd"), _ => null));
        Assert.Null(TerminalCollector.WorkingDirectoryOf(
            new ProcessEntry(7, 1, "cmd"), _ => Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
    }

    [Fact]
    public void A_terminal_with_one_session_names_it()
    {
        var processes = ProcessTable.From([Terminal, new(101, 100, "openconsole"), new(102, 100, "cmd"), new(103, 102, "ping")]);

        Assert.Equal(102, TerminalCollector.SingleSession(100, processes)!.Value.ProcessId);
    }

    [Fact]
    public void A_terminal_with_several_sessions_or_none_names_nothing()
    {
        var two = ProcessTable.From(
            [Terminal, new(101, 100, "openconsole"), new(102, 100, "cmd"), new(103, 100, "openconsole"), new(104, 100, "cmd")]);
        var none = ProcessTable.From([Terminal, new(101, 100, "openconsole")]);

        Assert.Null(TerminalCollector.SingleSession(100, two));
        Assert.Null(TerminalCollector.SingleSession(100, none));
    }

    /// <summary>
    /// Checks the process-parameter layout against a real cmd.exe started by this test in a temp folder, and that
    /// "cd" inside cmd is what the reader then sees. No window is shown.
    /// </summary>
    [Fact]
    public async Task The_folder_of_a_real_cmd_process_is_read_and_follows_cd()
    {
        var root = Directory.CreateTempSubdirectory("WTFIXTURE-cwd-").FullName;
        var sub = Directory.CreateDirectory(Path.Combine(root, "klient acme")).FullName;
        using var cmd = Process.Start(new ProcessStartInfo("cmd.exe", "/q /k")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        })!;
        try
        {
            Assert.Equal(root, await WaitForAsync(cmd.Id, root), ignoreCase: true);

            await cmd.StandardInput.WriteLineAsync("cd \"klient acme\"");
            await cmd.StandardInput.FlushAsync();

            Assert.Equal(sub, await WaitForAsync(cmd.Id, sub), ignoreCase: true);
        }
        finally
        {
            cmd.Kill();
            await cmd.WaitForExitAsync();
            await DeleteAsync(root);
        }
    }

    /// <summary>The killed process lets go of its current directory a moment after it exits.</summary>
    private static async Task DeleteAsync(string directory)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
                return;
            }
            catch (IOException)
            {
                await Task.Delay(100);
            }
        }
    }

    private static async Task<string?> WaitForAsync(int processId, string expected)
    {
        string? last = null;
        for (var attempt = 0; attempt < 50; attempt++)
        {
            last = ProcessWorkingDirectory.TryRead(processId);
            if (string.Equals(last, expected, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            await Task.Delay(100);
        }

        return last;
    }
}

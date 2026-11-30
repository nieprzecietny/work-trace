using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using WorkTrace.App.Hosting;
using WorkTrace.App.Runtime;

namespace WorkTrace.App.Tests.Runtime;

public sealed class HostingTests
{
    [Fact]
    public void Log_file_never_contains_messages_or_exception_text()
    {
        const string marker = "WTLOGMARKER-c:\\Users\\someone\\secret.txt";
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "logs", "worktrace.log");
        using var provider = new SafeFileLoggerProvider(path);
        var logger = provider.CreateLogger("WorkTrace.Test");

        logger.LogError(new EventId(7, "Failure"), new FileNotFoundException($"Could not find {marker}", marker), "Opening {Path} failed", marker);
        logger.LogWarning($"Interpolated {marker}");
        try
        {
            throw new InvalidOperationException(marker, new ArgumentException(marker));
        }
        catch (InvalidOperationException ex)
        {
            logger.LogCritical(ex, "Crash");
        }

        var text = File.ReadAllText(path);
        Assert.DoesNotContain("WTLOGMARKER", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret.txt", text, StringComparison.Ordinal);
        Assert.Contains("System.IO.FileNotFoundException", text, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException", text, StringComparison.Ordinal);
        Assert.Contains("System.ArgumentException", text, StringComparison.Ordinal);
        Assert.Contains("WorkTrace.Test [7 Failure]", text, StringComparison.Ordinal);
        Assert.Contains(nameof(Log_file_never_contains_messages_or_exception_text), text, StringComparison.Ordinal); // stack trace
    }

    [Fact]
    public void Log_file_rotates_and_keeps_one_old_file()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "worktrace.log");
        using var provider = new SafeFileLoggerProvider(path, maxBytes: 2000);
        var logger = provider.CreateLogger("WorkTrace.Test");

        for (var i = 0; i < 200; i++)
        {
            logger.LogInformation(new EventId(i), "x");
        }

        Assert.True(new FileInfo(path).Length <= 2000);
        Assert.True(File.Exists(path + ".1"));
        Assert.Equal(2, Directory.GetFiles(dir.Path).Length);
    }

    [Fact]
    public void Demo_instances_are_unique_per_port_and_real_mode_per_user()
    {
        using var demo5210 = SingleInstance.Acquire(demo: true, demoPort: 5210);
        using var demo5211 = SingleInstance.Acquire(demo: true, demoPort: 5211);
        using var demo5210Again = SingleInstance.Acquire(demo: true, demoPort: 5210);

        Assert.True(demo5210.IsFirst);
        Assert.True(demo5211.IsFirst);
        Assert.False(demo5210Again.IsFirst);
        Assert.NotEqual(SingleInstance.ScopeOf(true, null), SingleInstance.ScopeOf(true, 5210));
        Assert.Equal(SingleInstance.ScopeOf(false, null), SingleInstance.ScopeOf(false, 5210));
        Assert.DoesNotContain(".demo", SingleInstance.ScopeOf(false, null), StringComparison.Ordinal);
    }

    [Fact]
    public void Data_dir_is_honoured_in_real_mode_only()
    {
        Assert.Equal(@"D:\tmp\wt", AppOptions.Parse(["--data-dir", @"D:\tmp\wt"]).DataDirectory);
        Assert.Null(AppOptions.Parse(["--demo", "--data-dir", @"D:\tmp\wt"]).DataDirectory);
        Assert.Null(AppOptions.Parse(["--port", "5210"]).Port);
        Assert.Equal(5210, AppOptions.Parse(["--demo", "--port", "5210"]).Port);

        var paths = DataPaths.Resolve(null);
        Assert.EndsWith(Path.Combine("WorkTrace", "worktrace.db"), paths.DatabasePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(paths.Directory, "model"), paths.ModelDirectory);
    }

    /// <summary>The update check: the one file that may use a network API (design section 2.1).</summary>
    private static readonly string UpdateCheckFile = Path.Combine("src", "WorkTrace.App", "Services", "UpdateChecker.cs");

    private static (string Root, List<string> Files) SourceFiles(params string[] patterns)
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "WorkTrace.sln")))
        {
            root = Path.GetDirectoryName(root);
        }

        Assert.NotNull(root);
        var files = patterns
            .SelectMany(pattern => Directory.EnumerateFiles(Path.Combine(root, "src"), pattern, SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.True(files.Count > 50, $"only {files.Count} source files found");
        return (root, files);
    }

    /// <summary>
    /// Design section 2.1: the application makes no outbound network connection of its own. The update check,
    /// which the user starts by hand, is the one exception and lives in one file; nothing else may use a network API.
    /// </summary>
    [Fact]
    public void Source_uses_no_outbound_network_api_outside_the_update_check()
    {
        var (root, files) = SourceFiles("*.cs");
        var forbidden = new Regex(@"\b(HttpClient|WebClient|TcpClient|WebRequest|SocketsHttpHandler|HttpMessageInvoker)\b|\bDns\.|\bnew\s+Socket\b", RegexOptions.CultureInvariant);

        var hits = files
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: Path.GetRelativePath(root, f), Line: i + 1, Text: line)))
            .Where(x => forbidden.IsMatch(x.Text))
            .ToList();

        var elsewhere = hits.Where(x => !x.File.Equals(UpdateCheckFile, StringComparison.OrdinalIgnoreCase)).Select(x => $"{x.File}:{x.Line}").ToList();
        Assert.True(elsewhere.Count == 0, "Outbound network API used at: " + string.Join(", ", elsewhere));
        // The allowance is for a file that exists and uses it; when the update check goes, so does the exception.
        Assert.Contains(hits, x => x.File.Equals(UpdateCheckFile, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The update check runs only when the user presses the button: nothing but the settings page may hold the
    /// checker, so no background job, tray action or assistant tool can start a connection.
    /// </summary>
    [Fact]
    public void Only_the_settings_page_can_start_the_update_check()
    {
        var (root, files) = SourceFiles("*.cs", "*.razor");

        var users = files
            .Where(f => File.ReadAllText(f).Contains("IUpdateChecker", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            [
                "src/WorkTrace.App/Components/Pages/Settings.razor",
                "src/WorkTrace.App/Services/AppServiceCollectionExtensions.cs",
                "src/WorkTrace.App/Services/UpdateChecker.cs",
            ],
            users);
    }

    /// <summary>Every address in the update check is the project's own page on GitHub.</summary>
    [Fact]
    public void The_update_check_knows_no_address_but_the_projects_own()
    {
        var (root, _) = SourceFiles("*.cs");

        var addresses = Regex.Matches(File.ReadAllText(Path.Combine(root, UpdateCheckFile)), @"https?://[^\s""<>]+")
            .Select(match => match.Value)
            .Distinct()
            .ToList();

        Assert.NotEmpty(addresses);
        Assert.All(addresses, address => Assert.True(
            address.StartsWith("https://github.com/nieprzecietny/work-trace", StringComparison.Ordinal)
            || address.StartsWith("https://api.github.com/repos/nieprzecietny/work-trace/", StringComparison.Ordinal),
            address));
    }
}

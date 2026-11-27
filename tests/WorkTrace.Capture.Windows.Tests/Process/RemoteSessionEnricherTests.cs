using System.Net;
using WorkTrace.Capture.Windows.Processes;
using WorkTrace.Capture.Windows.SystemNative;
using WorkTrace.Capture.Windows.TopLevel;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Tests.Processes;

public class RemoteSessionEnricherTests
{
    private static RdpFileInfo? NoRdp(string path) => null;

    private static PuttySession? NoPutty(string name, bool kitty) => null;

    [Fact]
    public void Rdp_file_supplies_host_and_user()
    {
        string? requested = null;
        var attributes = RemoteSessionEnricher.BuildStaticAttributes(
            RemoteKind.Rdp,
            "mstsc",
            """mstsc.exe "D:\rdp\acme.rdp" """,
            path => { requested = path; return new RdpFileInfo("ts01.acme.example", "ACME\\jdoe"); },
            NoPutty);

        Assert.Equal(@"D:\rdp\acme.rdp", requested);
        Assert.Equal("ts01.acme.example", attributes[AttrKeys.Host]);
        Assert.Equal("ACME\\jdoe", attributes[AttrKeys.User]);
        Assert.Equal("""mstsc.exe "D:\rdp\acme.rdp" """, attributes[AttrKeys.CommandLine]);
    }

    [Fact]
    public void Putty_session_supplies_session_host_and_user()
    {
        (string Name, bool Kitty)? requested = null;
        var attributes = RemoteSessionEnricher.BuildStaticAttributes(
            RemoteKind.PuttyFamily,
            "kitty",
            """kitty.exe -load "Globex DB" """,
            NoRdp,
            (name, kitty) => { requested = (name, kitty); return new PuttySession("db.globex.example", "root"); });

        Assert.Equal(("Globex DB", true), requested);
        Assert.Equal("Globex DB", attributes[AttrKeys.Session]);
        Assert.Equal("db.globex.example", attributes[AttrKeys.Host]);
        Assert.Equal("root", attributes[AttrKeys.User]);
    }

    [Fact]
    public void Unknown_session_keeps_only_the_name()
    {
        var attributes = RemoteSessionEnricher.BuildStaticAttributes(RemoteKind.PuttyFamily, "putty", "putty.exe @acme", NoRdp, NoPutty);

        Assert.Equal("acme", attributes[AttrKeys.Session]);
        Assert.False(attributes.ContainsKey(AttrKeys.Host));
    }

    [Fact]
    public void Describe_redacts_and_adds_the_endpoint()
    {
        var cache = new ProcessInfoCache(
            pid => pid == 4242 ? "plink.exe -ssh jdoe@ssh.acme.example -pw hunter2 uptime" : null,
            _ => new Dictionary<int, string?>());
        var enricher = new RemoteSessionEnricher(
            cache,
            NoRdp,
            NoPutty,
            () => [new TcpRemote(4242, IPAddress.Parse("127.0.0.1"), 22), new TcpRemote(4242, IPAddress.Parse("192.0.2.44"), 22), new TcpRemote(7, IPAddress.Parse("192.0.2.99"), 22)]);
        var budget = CollectBudget.For(TimeSpan.FromSeconds(5), CancellationToken.None);

        var result = enricher.Describe([(new ProcessIdentity(4242, 1, "plink"), RemoteKind.PuttyFamily)], budget);

        var attributes = result[4242];
        Assert.DoesNotContain("hunter2", attributes[AttrKeys.CommandLine], StringComparison.Ordinal);
        Assert.Contains("-pw ***", attributes[AttrKeys.CommandLine], StringComparison.Ordinal);
        Assert.Equal("192.0.2.44", attributes[AttrKeys.Ip]);
        Assert.Equal("22", attributes[AttrKeys.Port]);
    }

    [Fact]
    public void Command_lines_are_cached_by_pid_and_start_time()
    {
        var reads = 0;
        var cache = new ProcessInfoCache(_ => { reads++; return "ssh.exe jdoe@ssh.acme.example"; }, _ => new Dictionary<int, string?>());
        var budget = CollectBudget.For(TimeSpan.FromSeconds(5), CancellationToken.None);

        cache.GetCommandLines([new ProcessIdentity(10, 100, "ssh")], budget);
        cache.GetCommandLines([new ProcessIdentity(10, 100, "ssh")], budget);
        cache.GetCommandLines([new ProcessIdentity(10, 200, "ssh")], budget); // PID reused by a new process

        Assert.Equal(2, reads);
    }

    [Fact]
    public void Unreadable_processes_fall_back_to_one_batch_lookup_and_are_redacted()
    {
        var batches = 0;
        var cache = new ProcessInfoCache(
            _ => null,
            pids => { batches++; return pids.ToDictionary(pid => pid, pid => (string?)$"ssh.exe -o password=s3cret jdoe@h{pid}"); });
        var budget = CollectBudget.For(TimeSpan.FromSeconds(5), CancellationToken.None);
        ProcessIdentity[] processes = [new(1, 1, "ssh"), new(2, 2, "ssh")];

        var first = cache.GetCommandLines(processes, budget);
        var second = cache.GetCommandLines(processes, budget);

        Assert.Equal(1, batches);
        Assert.Equal("ssh.exe -o password=*** jdoe@h1", first[1]);
        Assert.Equal("ssh.exe -o password=*** jdoe@h2", second[2]);
    }

    [Theory]
    [InlineData("mstsc", 1)]
    [InlineData("putty", 2)]
    [InlineData("kitty", 2)]
    [InlineData("plink", 2)]
    [InlineData("ssh", 3)]
    [InlineData("chrome", 0)]
    public void Classifies_remote_clients(string process, int expected)
    {
        Assert.Equal((RemoteKind)expected, RemoteKinds.Classify(process));
    }
}

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using WorkTrace.App.Hosting;

namespace WorkTrace.App.Tests;

/// <summary>
/// What the start does when the saved dashboard port is blocked. The ports are held by the test itself and the
/// only program that gets closed is a cmd.exe the test started.
/// </summary>
public sealed class PortConflictTests
{
    private static readonly PortHolder Closable = new(4321, "acme-sync", CanClose: true);

    private sealed class FakeHandler : IPortConflictHandler
    {
        public Func<int, SocketError, PortConflict> DescribeWith { get; set; } = (port, _) => new PortConflict(port, PortBlock.Program, Closable);

        public PortChoice Answer { get; set; } = PortChoice.UseAnotherPort;

        public Func<PortHolder, bool> CloseWith { get; set; } = _ => true;

        public List<PortConflict> Asked { get; } = [];

        public List<PortHolder> Closed { get; } = [];

        public PortConflict Describe(int port, SocketError error) => DescribeWith(port, error);

        public Task<PortChoice> AskAsync(PortConflict conflict, CancellationToken ct)
        {
            Asked.Add(conflict);
            return Task.FromResult(Answer);
        }

        public Task<bool> CloseAsync(PortHolder holder, CancellationToken ct)
        {
            Closed.Add(holder);
            return Task.FromResult(CloseWith(holder));
        }
    }

    /// <summary>A settings store whose saved dashboard port is held by a listener of this test.</summary>
    private static async Task<(TestApp App, TcpListener Holder, int Port)> BlockedAsync()
    {
        var holder = new TcpListener(IPAddress.Loopback, 0);
        holder.Start();
        var port = ((IPEndPoint)holder.LocalEndpoint).Port;
        var app = new TestApp(DateTimeOffset.UtcNow);
        await app.Settings.SaveAsync(new() { DashboardPort = port });
        return (app, holder, port);
    }

    [Fact]
    public async Task Closing_the_holder_on_request_keeps_the_saved_port()
    {
        var (app, holder, saved) = await BlockedAsync();
        using var _ = holder;
        var handler = new FakeHandler
        {
            Answer = PortChoice.CloseProgram,
            CloseWith = _ =>
            {
                holder.Stop();
                return true;
            },
        };
        var endpoint = new DashboardEndpoint();

        var port = await endpoint.ResolvePortAsync(app.Settings, handler);

        Assert.Equal(saved, port);
        Assert.Null(endpoint.SavedPortConflict);
        Assert.Equal(saved, (await app.Settings.GetAsync()).DashboardPort);
        Assert.Equal(new PortConflict(saved, PortBlock.Program, Closable), Assert.Single(handler.Asked));
        Assert.Equal(Closable, Assert.Single(handler.Closed));
    }

    [Fact]
    public async Task Another_port_is_used_and_saved_when_that_is_the_answer_and_nothing_is_closed()
    {
        var (app, holder, saved) = await BlockedAsync();
        using var _ = holder;
        var handler = new FakeHandler { Answer = PortChoice.UseAnotherPort };
        var endpoint = new DashboardEndpoint();

        var port = await endpoint.ResolvePortAsync(app.Settings, handler);

        Assert.NotEqual(saved, port);
        Assert.Equal(port, (await app.Settings.GetAsync()).DashboardPort);
        Assert.Equal(new PortConflict(saved, PortBlock.Program, Closable), endpoint.SavedPortConflict);
        Assert.Equal(saved, endpoint.ReplacedSavedPort);
        Assert.Single(handler.Asked);
        Assert.Empty(handler.Closed);
    }

    [Fact]
    public async Task A_holder_that_does_not_close_gives_way_to_another_port()
    {
        var (app, holder, saved) = await BlockedAsync();
        using var _ = holder;
        var handler = new FakeHandler { Answer = PortChoice.CloseProgram, CloseWith = _ => false };
        var endpoint = new DashboardEndpoint();

        var port = await endpoint.ResolvePortAsync(app.Settings, handler);

        Assert.NotEqual(saved, port);
        Assert.Equal(saved, endpoint.ReplacedSavedPort);
        Assert.Single(handler.Closed);
    }

    [Fact]
    public async Task A_port_that_stays_taken_after_its_holder_closed_is_replaced()
    {
        var (app, holder, saved) = await BlockedAsync();
        using var _ = holder;
        var handler = new FakeHandler { Answer = PortChoice.CloseProgram, CloseWith = _ => true };
        var endpoint = new DashboardEndpoint { PortReleaseWait = TimeSpan.FromMilliseconds(250) };

        var port = await endpoint.ResolvePortAsync(app.Settings, handler);

        Assert.NotEqual(saved, port);
        Assert.Equal(saved, endpoint.ReplacedSavedPort);
        Assert.Equal(port, (await app.Settings.GetAsync()).DashboardPort);
    }

    [Fact]
    public async Task No_question_is_asked_about_a_holder_that_cannot_be_closed()
    {
        var (app, holder, saved) = await BlockedAsync();
        using var _ = holder;
        var system = new PortHolder(4, "System", CanClose: false);
        var handler = new FakeHandler { Answer = PortChoice.CloseProgram, DescribeWith = (port, _) => new PortConflict(port, PortBlock.Program, system) };
        var endpoint = new DashboardEndpoint();

        var port = await endpoint.ResolvePortAsync(app.Settings, handler);

        Assert.NotEqual(saved, port);
        Assert.Empty(handler.Asked);
        Assert.Empty(handler.Closed);
        Assert.Equal(system, endpoint.SavedPortConflict!.Holder);
    }

    [Fact]
    public async Task No_question_is_asked_about_a_port_windows_reserved_because_nothing_holds_it()
    {
        var (app, holder, saved) = await BlockedAsync();
        using var _ = holder;
        var handler = new FakeHandler { Answer = PortChoice.CloseProgram, DescribeWith = (port, _) => PortConflict.FromError(port, SocketError.AccessDenied) };
        var endpoint = new DashboardEndpoint();

        var port = await endpoint.ResolvePortAsync(app.Settings, handler);

        Assert.NotEqual(saved, port);
        Assert.Empty(handler.Asked);
        Assert.Equal(new PortConflict(saved, PortBlock.WindowsReservation), endpoint.SavedPortConflict);
    }

    [Fact]
    public async Task Without_a_handler_the_bind_error_alone_gives_the_reason()
    {
        var (app, holder, saved) = await BlockedAsync();
        using var _ = holder;
        var endpoint = new DashboardEndpoint();

        await endpoint.ResolvePortAsync(app.Settings);

        Assert.Equal(SocketError.AddressAlreadyInUse, DashboardEndpoint.ProbeListen(saved));
        Assert.Equal(new PortConflict(saved, PortBlock.Unknown), endpoint.SavedPortConflict);
        Assert.Equal(PortBlock.WindowsReservation, PortConflict.FromError(saved, SocketError.AccessDenied).Block);
    }

    [Fact]
    public void The_holder_of_a_port_is_found_in_the_tcp_table_and_named()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var self = Process.GetCurrentProcess();

        var conflict = new WindowsPortConflictHandler().Describe(port, SocketError.AddressAlreadyInUse);

        Assert.Equal(Environment.ProcessId, TcpPortHolder.FindProcessId(port));
        Assert.Equal(PortBlock.Program, conflict.Block);

        // This process is never offered for closing.
        Assert.Equal(new PortHolder(Environment.ProcessId, self.ProcessName, CanClose: false), conflict.Holder);
    }

    [Fact]
    public void A_port_nothing_holds_has_no_holder_and_the_error_tells_the_reason()
    {
        var port = DashboardEndpoint.PickFreePort();
        var handler = new WindowsPortConflictHandler();

        Assert.Null(TcpPortHolder.FindProcessId(port));
        Assert.Equal(new PortConflict(port, PortBlock.WindowsReservation), handler.Describe(port, SocketError.AccessDenied));
        Assert.Equal(new PortConflict(port, PortBlock.Unknown), handler.Describe(port, SocketError.AddressAlreadyInUse));
    }

    [Fact]
    public async Task A_program_without_a_window_is_ended_and_its_port_becomes_free()
    {
        using var cmd = Process.Start(new ProcessStartInfo("cmd.exe", "/q /k")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        })!;
        try
        {
            var holder = WindowsPortConflictHandler.DescribeProcess(cmd.Id);
            Assert.Equal(new PortHolder(cmd.Id, "cmd", CanClose: true), holder);

            Assert.True(await new WindowsPortConflictHandler().CloseAsync(holder!, CancellationToken.None));

            Assert.True(cmd.HasExited);
            Assert.Null(WindowsPortConflictHandler.DescribeProcess(cmd.Id));
        }
        finally
        {
            if (!cmd.HasExited)
            {
                cmd.Kill();
                await cmd.WaitForExitAsync();
            }
        }
    }

    [Fact]
    public async Task Only_the_program_that_was_named_is_closed()
    {
        var handler = new WindowsPortConflictHandler();

        // The process id belongs to another program by now (here: this one): it is left alone and counts as gone.
        Assert.True(await handler.CloseAsync(new PortHolder(Environment.ProcessId, "acme-sync", CanClose: true), CancellationToken.None));

        // No such process: gone already.
        Assert.True(await handler.CloseAsync(new PortHolder(int.MaxValue - 3, "acme-sync", CanClose: true), CancellationToken.None));
        Assert.Null(WindowsPortConflictHandler.DescribeProcess(int.MaxValue - 3));
    }

    [Fact]
    public void The_texts_name_the_reason_both_ports_and_what_is_left_to_the_user()
    {
        var program = new PortConflict(41000, PortBlock.Program, Closable);
        var reserved = new PortConflict(51234, PortBlock.WindowsReservation);
        var unknown = new PortConflict(41000, PortBlock.Unknown);

        Assert.Equal("zajmuje go program acme-sync", PortConflictTexts.Cause(program));
        Assert.Equal("zarezerwował go system Windows (Hyper-V, WinNAT)", PortConflictTexts.Cause(reserved));
        Assert.Equal("zajmuje go inny program", PortConflictTexts.Cause(unknown));
        Assert.Equal(
            "Port 51234 był przy starcie niedostępny: zarezerwował go system Windows (Hyper-V, WinNAT). Aplikacja wybrała i zapisała nowy: 27015. "
            + "Programy ustawione na stary adres, na przykład asystent korzystający z MCP, trzeba przestawić na nowy.",
            PortConflictTexts.Replaced(reserved, 27015));
        Assert.Equal(
            "Port 41000 był niedostępny: zajmuje go program acme-sync. Panel działa na nowym porcie 27015. "
            + "Adres wpisany w innych programach (asystent, MCP) trzeba poprawić.",
            PortConflictTexts.Notice(program, 27015));

        var longName = new PortConflict(41000, PortBlock.Program, new PortHolder(1, new string('a', 400), CanClose: true));
        Assert.Equal(PortConflictTexts.BalloonLimit, PortConflictTexts.Notice(longName, 27015).Length);
    }
}

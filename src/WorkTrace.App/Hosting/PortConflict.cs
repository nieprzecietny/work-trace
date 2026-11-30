using System.Net.Sockets;

namespace WorkTrace.App.Hosting;

/// <summary>Why the saved dashboard port cannot be listened on.</summary>
public enum PortBlock
{
    /// <summary>Taken, and it could not be told by what.</summary>
    Unknown,

    /// <summary>A program holds the port.</summary>
    Program,

    /// <summary>
    /// The port lies in a range Windows reserved (Hyper-V, WinNAT). No program holds it, so there is nothing to
    /// name and nothing to close.
    /// </summary>
    WindowsReservation,
}

/// <summary>The program that holds a port.</summary>
/// <param name="ProcessId">Its process id.</param>
/// <param name="Name">Its process name, without ".exe".</param>
/// <param name="CanClose">False for a program this process may not end: the system's, another user's, an elevated one.</param>
public sealed record PortHolder(int ProcessId, string Name, bool CanClose);

/// <summary>A port that cannot be listened on, and what is known about the reason.</summary>
public sealed record PortConflict(int Port, PortBlock Block, PortHolder? Holder = null)
{
    /// <summary>What the bind error alone says, when no holder was found.</summary>
    public static PortConflict FromError(int port, SocketError error) =>
        new(port, error == SocketError.AccessDenied ? PortBlock.WindowsReservation : PortBlock.Unknown);
}

/// <summary>The user's answer to "a program holds the port".</summary>
public enum PortChoice
{
    /// <summary>Also the answer when there is none: the tracker must start.</summary>
    UseAnotherPort,

    CloseProgram,
}

/// <summary>
/// What the start needs when the saved port is blocked: who holds it, the question to the user, and the closing of
/// the holder. Behind an interface so that the decision in <see cref="DashboardEndpoint.ResolvePortAsync"/> runs in
/// tests without a window and without ending anything.
/// </summary>
public interface IPortConflictHandler
{
    /// <summary>Names the holder when there is one; otherwise the reason the bind error gives.</summary>
    PortConflict Describe(int port, SocketError error);

    /// <summary>Asks about a holder that can be closed. Answers within a limited time.</summary>
    Task<PortChoice> AskAsync(PortConflict conflict, CancellationToken ct);

    /// <summary>Closes the holder. True when it has ended.</summary>
    Task<bool> CloseAsync(PortHolder holder, CancellationToken ct);
}

/// <summary>The words for a blocked port, shared by the tray and the settings page.</summary>
public static class PortConflictTexts
{
    /// <summary>The longest text a notification-area balloon takes.</summary>
    public const int BalloonLimit = 255;

    /// <summary>Completes "Port N był niedostępny: …".</summary>
    public static string Cause(PortConflict conflict) => conflict switch
    {
        { Holder: { } holder } => $"zajmuje go program {holder.Name}",
        { Block: PortBlock.WindowsReservation } => "zarezerwował go system Windows (Hyper-V, WinNAT)",
        _ => "zajmuje go inny program",
    };

    /// <summary>For the settings page: what happened at start and what is left to the user.</summary>
    public static string Replaced(PortConflict conflict, int newPort) =>
        $"Port {conflict.Port} był przy starcie niedostępny: {Cause(conflict)}. Aplikacja wybrała i zapisała nowy: {newPort}. "
        + "Programy ustawione na stary adres, na przykład asystent korzystający z MCP, trzeba przestawić na nowy.";

    /// <summary>The same for a balloon, short.</summary>
    public static string Notice(PortConflict conflict, int newPort)
    {
        var text = $"Port {conflict.Port} był niedostępny: {Cause(conflict)}. Panel działa na nowym porcie {newPort}. "
            + "Adres wpisany w innych programach (asystent, MCP) trzeba poprawić.";
        return text.Length <= BalloonLimit ? text : text[..(BalloonLimit - 1)] + "…";
    }
}

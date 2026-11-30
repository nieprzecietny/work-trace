using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using WorkTrace.App.Tray;

namespace WorkTrace.App.Hosting;

/// <summary>
/// The real <see cref="IPortConflictHandler"/>: the holder comes from the system's TCP table, the question is a
/// tray card, and closing is as gentle as the holder allows.
/// </summary>
/// <remarks>
/// Of the holder only the process id and the process name are read; never a window title, a command line or a
/// path. Neither is logged.
/// </remarks>
public sealed class WindowsPortConflictHandler : IPortConflictHandler
{
    /// <summary>How long a program with a window gets to close after it was asked to.</summary>
    public static readonly TimeSpan PoliteWait = TimeSpan.FromSeconds(15);

    /// <summary>How long an ended program gets to be gone.</summary>
    public static readonly TimeSpan EndWait = TimeSpan.FromSeconds(5);

    public PortConflict Describe(int port, SocketError error) =>
        TcpPortHolder.FindProcessId(port) is { } processId && DescribeProcess(processId) is { } holder
            ? new PortConflict(port, PortBlock.Program, holder)
            : PortConflict.FromError(port, error);

    public Task<PortChoice> AskAsync(PortConflict conflict, CancellationToken ct) => PortConflictForm.AskAsync(conflict, ct);

    /// <summary>
    /// A program with a window is asked to close, as if its cross was clicked: it may ask about unsaved work, gets
    /// <see cref="PoliteWait"/> for it and is never ended by force. A program without a window (a server, a
    /// console tool) cannot be asked, so it is ended.
    /// </summary>
    public async Task<bool> CloseAsync(PortHolder holder, CancellationToken ct)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(holder.ProcessId);
        }
        catch (ArgumentException)
        {
            // Gone already.
            return true;
        }

        using (process)
        {
            try
            {
                // The id may belong to another program by now. Only the one that was named to the user is closed.
                if (!string.Equals(process.ProcessName, holder.Name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (process.MainWindowHandle != 0)
                {
                    return process.CloseMainWindow() && await ExitsWithinAsync(process, PoliteWait, ct);
                }

                process.Kill();
                return await ExitsWithinAsync(process, EndWait, ct);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                // Not ours to end after all, or it ended on its own between two calls: the port check decides.
                return HasExited(process);
            }
        }
    }

    /// <summary>Name and closability of a process; null when it is gone.</summary>
    internal static PortHolder? DescribeProcess(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return new PortHolder(processId, process.ProcessName, CanEnd(process));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    private static bool CanEnd(Process process)
    {
        if (process.Id == Environment.ProcessId)
        {
            return false;
        }

        try
        {
            // Opens the process with full access, which is what ending it takes. Refused for the system's
            // processes, another user's and elevated ones.
            return !process.SafeHandle.IsInvalid;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    private static async Task<bool> ExitsWithinAsync(Process process, TimeSpan limit, CancellationToken ct)
    {
        try
        {
            await process.WaitForExitAsync(ct).WaitAsync(limit, ct);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>Finds the process that holds a TCP port, in the system's table of TCP endpoints with their owners.</summary>
internal static class TcpPortHolder
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidAll = 5;
    private const uint ErrorInsufficientBuffer = 122;
    private const int StateListen = 2;
    private const int LoopbackV4 = 0x0100007F;

    // MIB_TCPROW_OWNER_PID: state, local address, local port, remote address, remote port, owning process id.
    private const int RowSizeV4 = 24;

    // MIB_TCP6ROW_OWNER_PID: local address (16), local scope, local port, remote address (16), remote scope,
    // remote port, state, owning process id.
    private const int RowSizeV6 = 56;

    /// <summary>
    /// The process whose endpoint keeps a listener on 127.0.0.1 off the port: one bound to the port on every
    /// address or on the loopback address. A listener is preferred to a connection. Null when there is none, as
    /// for a port inside a range Windows reserved.
    /// </summary>
    public static int? FindProcessId(int port) => Find(AfInet, port) ?? Find(AfInet6, port);

    private static int? Find(int family, int port)
    {
        var size = 0;
        var error = GetExtendedTcpTable(0, ref size, false, family, TcpTableOwnerPidAll, 0);

        // The table can grow between the two calls.
        for (var attempt = 0; attempt < 4 && error == ErrorInsufficientBuffer && size > 0; attempt++)
        {
            var table = Marshal.AllocHGlobal(size);
            try
            {
                error = GetExtendedTcpTable(table, ref size, false, family, TcpTableOwnerPidAll, 0);
                if (error == 0)
                {
                    return Scan(table, size, family, port);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(table);
            }
        }

        return null;
    }

    private static int? Scan(nint table, int size, int family, int port)
    {
        var rowSize = family == AfInet ? RowSizeV4 : RowSizeV6;
        var count = Math.Min(Marshal.ReadInt32(table), (size - sizeof(int)) / rowSize);
        int? connection = null;
        for (var i = 0; i < count; i++)
        {
            var row = table + sizeof(int) + (i * rowSize);
            var (state, rowPort, processId, onLoopback) = family == AfInet ? ReadV4(row) : ReadV6(row);
            if (rowPort != port || !onLoopback || processId <= 0)
            {
                continue;
            }

            if (state == StateListen)
            {
                return processId;
            }

            connection ??= processId;
        }

        return connection;
    }

    private static (int State, int Port, int ProcessId, bool OnLoopback) ReadV4(nint row)
    {
        var address = Marshal.ReadInt32(row, 4);
        return (Marshal.ReadInt32(row, 0), PortOf(Marshal.ReadInt32(row, 8)), Marshal.ReadInt32(row, 20), address is 0 or LoopbackV4);
    }

    private static (int State, int Port, int ProcessId, bool OnLoopback) ReadV6(nint row)
    {
        // Only "every address" counts: such a socket usually takes the IPv4 side as well, while ::1 does not.
        var any = Marshal.ReadInt64(row, 0) == 0 && Marshal.ReadInt64(row, 8) == 0;
        return (Marshal.ReadInt32(row, 48), PortOf(Marshal.ReadInt32(row, 20)), Marshal.ReadInt32(row, 52), any);
    }

    /// <summary>The table holds the port in network byte order in the low word.</summary>
    private static int PortOf(int raw) => ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(nint table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, uint reserved);
}

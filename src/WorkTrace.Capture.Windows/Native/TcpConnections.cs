using System.Net;

namespace WorkTrace.Capture.Windows.SystemNative;

/// <summary>Remote end of an established TCP connection owned by a process.</summary>
internal readonly record struct TcpRemote(int Pid, IPAddress Address, int Port);

/// <summary>Reads the system TCP tables (IPv4 and IPv6) with owning PIDs.</summary>
internal static unsafe class TcpConnections
{
    private const int StateEstablished = 5;

    /// <summary>Established connections only. Returns an empty list on failure.</summary>
    internal static List<TcpRemote> GetEstablished()
    {
        var result = new List<TcpRemote>(128);
        Read(SysIpHlp.AfInet, result);
        Read(SysIpHlp.AfInet6, result);
        return result;
    }

    private static void Read(int family, List<TcpRemote> result)
    {
        var size = 0;
        if (SysIpHlp.GetExtendedTcpTable(null, ref size, false, family, SysIpHlp.TcpTableOwnerPidConnections, 0) != SysIpHlp.ErrorInsufficientBuffer)
        {
            return;
        }

        for (var attempt = 0; attempt < 3 && size > 0; attempt++)
        {
            size += 1024;
            var buffer = new byte[size];
            fixed (byte* table = buffer)
            {
                var error = SysIpHlp.GetExtendedTcpTable(table, ref size, false, family, SysIpHlp.TcpTableOwnerPidConnections, 0);
                if (error == SysIpHlp.ErrorInsufficientBuffer)
                {
                    continue;
                }

                if (error != 0)
                {
                    return;
                }

                var count = *(uint*)table;
                if (family == SysIpHlp.AfInet)
                {
                    ParseV4(table, count, buffer.Length, result);
                }
                else
                {
                    ParseV6(table, count, buffer.Length, result);
                }

                return;
            }
        }
    }

    // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remoteAddr, remotePort, owningPid (6 DWORDs).
    private static void ParseV4(byte* table, uint count, int length, List<TcpRemote> result)
    {
        const int rowSize = 24;
        for (long i = 0; i < count && 4 + ((i + 1) * rowSize) <= length; i++)
        {
            var row = (uint*)(table + 4 + (i * rowSize));
            if (row[0] != StateEstablished)
            {
                continue;
            }

            result.Add(new TcpRemote(unchecked((int)row[5]), new IPAddress(row[3]), NetworkPort(row[4])));
        }
    }

    // MIB_TCP6ROW_OWNER_PID: localAddr[16], localScope, localPort, remoteAddr[16], remoteScope, remotePort, state, pid.
    private static void ParseV6(byte* table, uint count, int length, List<TcpRemote> result)
    {
        const int rowSize = 56;
        for (long i = 0; i < count && 4 + ((i + 1) * rowSize) <= length; i++)
        {
            var row = table + 4 + (i * rowSize);
            var state = *(uint*)(row + 48);
            if (state != StateEstablished)
            {
                continue;
            }

            var address = new IPAddress(new ReadOnlySpan<byte>(row + 24, 16));
            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            result.Add(new TcpRemote(unchecked((int)*(uint*)(row + 52)), address, NetworkPort(*(uint*)(row + 44))));
        }
    }

    private static int NetworkPort(uint value) => ((int)(value & 0xFF) << 8) | (int)((value >> 8) & 0xFF);
}

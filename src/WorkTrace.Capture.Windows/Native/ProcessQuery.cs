namespace WorkTrace.Capture.Windows.SystemNative;

/// <summary>A process seen by a collector: PID plus creation time, so PID reuse is detected.</summary>
internal readonly record struct ProcessIdentity(int Pid, long StartTime, string Name);

/// <summary>Cheap per-process queries that need only PROCESS_QUERY_LIMITED_INFORMATION.</summary>
internal static unsafe class ProcessQuery
{
    /// <summary>Lower-case image name without extension plus creation time (FILETIME ticks).</summary>
    internal static bool TryGetIdentity(int pid, out ProcessIdentity identity)
    {
        identity = default;
        if (pid <= 0)
        {
            return false;
        }

        var handle = SysKernel32.OpenProcess(SysKernel32.ProcessQueryLimitedInformation, false, pid);
        if (handle == 0)
        {
            return false;
        }

        try
        {
            long start = SysKernel32.GetProcessTimes(handle, out var creation, out _, out _, out _) ? creation : 0;
            const int max = 1024;
            var buffer = stackalloc char[max];
            var size = max;
            if (!SysKernel32.QueryFullProcessImageName(handle, 0, buffer, ref size) || size <= 0)
            {
                return false;
            }

            identity = new ProcessIdentity(pid, start, ExeName(new string(buffer, 0, size)));
            return true;
        }
        finally
        {
            SysKernel32.CloseHandle(handle);
        }
    }

    /// <summary>
    /// Raw (unredacted) command line through NtQueryInformationProcess(ProcessCommandLineInformation).
    /// The caller must redact it immediately. Null when not accessible.
    /// </summary>
    internal static string? TryReadCommandLine(int pid)
    {
        var handle = SysKernel32.OpenProcess(SysKernel32.ProcessQueryLimitedInformation, false, pid);
        if (handle == 0)
        {
            return null;
        }

        try
        {
            var length = 1024;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var buffer = new byte[length];
                fixed (byte* pointer = buffer)
                {
                    var status = SysNtDll.NtQueryInformationProcess(handle, SysNtDll.ProcessCommandLineInformation, pointer, length, out var needed);
                    if (status == 0)
                    {
                        // UNICODE_STRING { USHORT Length; USHORT MaximumLength; PWSTR Buffer; } at the start of the buffer.
                        var bytes = *(ushort*)pointer;
                        var text = *(char**)(pointer + IntPtr.Size);
                        return bytes == 0 || text == null ? "" : new string(text, 0, bytes / 2);
                    }

                    if (status is not (SysNtDll.StatusInfoLengthMismatch or SysNtDll.StatusBufferOverflow or SysNtDll.StatusBufferTooSmall)
                        || needed <= length || needed > 1 << 17)
                    {
                        return null;
                    }

                    length = needed;
                }
            }

            return null;
        }
        finally
        {
            SysKernel32.CloseHandle(handle);
        }
    }

    internal static string ExeName(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.ToLowerInvariant();
    }
}

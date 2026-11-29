using System.Runtime.InteropServices;
using WorkTrace.Capture.Windows.SystemNative;

namespace WorkTrace.Capture.Windows.Terminal;

/// <summary>
/// The current directory of another process, read from its process parameters. This is how a console tab that
/// shows only "cmd.exe" in its title can still be told apart by the folder it works in.
/// </summary>
/// <remarks>
/// Only the directory is read: no command line, no environment, no console content. Works for 64-bit processes
/// of the same user at the same or a lower integrity level; an elevated console is not readable from a
/// non-elevated application and yields null. The layout of the process parameters is not a documented contract,
/// but it has been stable across 64-bit Windows versions; <c>ProcessWorkingDirectoryTests</c> checks it against
/// a real child process.
/// </remarks>
internal static unsafe partial class ProcessWorkingDirectory
{
    private const uint ProcessQueryInformation = 0x0400;
    private const uint ProcessVmRead = 0x0010;
    private const int ProcessBasicInformationClass = 0;

    // PEB.ProcessParameters and RTL_USER_PROCESS_PARAMETERS.CurrentDirectory.DosPath (64-bit layout).
    private const int PebProcessParametersOffset = 0x20;
    private const int CurrentDirectoryLengthOffset = 0x38;
    private const int CurrentDirectoryBufferOffset = 0x40;
    private const int MaxPathBytes = 2 * 32767;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public nint ExitStatus;
        public nint PebBaseAddress;
        public nint AffinityMask;
        public nint BasePriority;
        public nint UniqueProcessId;
        public nint InheritedFromUniqueProcessId;
    }

    /// <summary>The process's current directory without a trailing separator, or null when it cannot be read.</summary>
    public static string? TryRead(int processId)
    {
        if (processId <= 0 || !Environment.Is64BitProcess)
        {
            return null;
        }

        var handle = SysKernel32.OpenProcess(ProcessQueryInformation | ProcessVmRead, false, processId);
        if (handle == 0)
        {
            return null;
        }

        try
        {
            // A 32-bit process has a different layout; shells are 64-bit on a 64-bit system.
            if (!IsWow64Process(handle, out var is32Bit) || is32Bit)
            {
                return null;
            }

            ProcessBasicInformation info;
            if (SysNtDll.NtQueryInformationProcess(handle, ProcessBasicInformationClass, &info, sizeof(ProcessBasicInformation), out _) != 0
                || info.PebBaseAddress == 0)
            {
                return null;
            }

            nint parameters;
            if (!Read(handle, info.PebBaseAddress + PebProcessParametersOffset, &parameters, sizeof(nint)) || parameters == 0)
            {
                return null;
            }

            ushort bytes;
            nint buffer;
            if (!Read(handle, parameters + CurrentDirectoryLengthOffset, &bytes, sizeof(ushort))
                || !Read(handle, parameters + CurrentDirectoryBufferOffset, &buffer, sizeof(nint))
                || bytes == 0 || bytes > MaxPathBytes || (bytes & 1) != 0 || buffer == 0)
            {
                return null;
            }

            var chars = new char[bytes / 2];
            fixed (char* target = chars)
            {
                if (!Read(handle, buffer, target, bytes))
                {
                    return null;
                }
            }

            return Normalize(new string(chars));
        }
        finally
        {
            SysKernel32.CloseHandle(handle);
        }
    }

    /// <summary>"D:\work\acme\" -> "D:\work\acme"; a drive root keeps its separator. Null for anything not rooted.</summary>
    internal static string? Normalize(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        var path = directory.Trim();
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            path = path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + path[8..] : path[4..];
        }

        var rooted = (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\')
            || path.StartsWith(@"\\", StringComparison.Ordinal);
        if (!rooted)
        {
            return null;
        }

        var trimmed = path.TrimEnd('\\');
        return trimmed.Length == 2 ? trimmed + @"\" : trimmed;
    }

    /// <summary>
    /// False for directories that say nothing about the work: a drive root, the user's profile folder itself and
    /// anything inside the Windows directory (where a console starts by default).
    /// </summary>
    internal static bool IsInformative(string directory, string? userProfile = null, string? windowsDirectory = null)
    {
        userProfile ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        windowsDirectory ??= Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        if (directory.Length <= 3)
        {
            return false;
        }

        if (userProfile.Length > 0 && directory.Equals(userProfile.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var windows = windowsDirectory.TrimEnd('\\');
        return windows.Length == 0
            || !(directory.Equals(windows, StringComparison.OrdinalIgnoreCase)
                || directory.StartsWith(windows + @"\", StringComparison.OrdinalIgnoreCase));
    }

    private static bool Read(nint process, nint address, void* buffer, int size) =>
        ReadProcessMemory(process, address, buffer, size, out var read) && read == size;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadProcessMemory(nint process, nint baseAddress, void* buffer, nint size, out nint bytesRead);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWow64Process(nint process, [MarshalAs(UnmanagedType.Bool)] out bool wow64Process);
}

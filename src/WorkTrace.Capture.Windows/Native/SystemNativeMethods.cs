using System.Runtime.InteropServices;

namespace WorkTrace.Capture.Windows.SystemNative;

// P/Invoke declarations used by the system collectors (windows, presence, processes, network).
// Kept separate from any other interop in this assembly on purpose.

internal static unsafe partial class SysUser32
{
    internal const uint GaRootOwner = 3;
    internal const uint GwOwner = 4;
    internal const int GwlExStyle = -20;
    internal const int WsExToolWindow = 0x00000080;
    internal const int WsExAppWindow = 0x00040000;

    [LibraryImport("user32.dll")]
    internal static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    internal static partial nint GetAncestor(nint hwnd, uint flags);

    [LibraryImport("user32.dll")]
    internal static partial nint GetWindow(nint hwnd, uint command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")]
    internal static partial int GetWindowLong(nint hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")]
    internal static partial int GetWindowText(nint hwnd, char* buffer, int maxCount);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    internal static partial int GetClassName(nint hwnd, char* buffer, int maxCount);

    [LibraryImport("user32.dll")]
    internal static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint state);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EnumChildWindows(nint parent, delegate* unmanaged<nint, nint, int> callback, nint state);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetLastInputInfo(ref LastInputInfo info);

    [StructLayout(LayoutKind.Sequential)]
    internal struct LastInputInfo
    {
        public uint CbSize;
        public uint DwTime;
    }

    /// <summary>All top-level window handles, in z-order.</summary>
    internal static List<nint> EnumTopLevelWindows()
    {
        var handles = new List<nint>(256);
        var gc = GCHandle.Alloc(handles);
        try
        {
            EnumWindows(&AddHandle, GCHandle.ToIntPtr(gc));
        }
        finally
        {
            gc.Free();
        }

        return handles;
    }

    /// <summary>All descendant window handles of <paramref name="parent"/>.</summary>
    internal static List<nint> EnumChildren(nint parent)
    {
        var handles = new List<nint>(16);
        var gc = GCHandle.Alloc(handles);
        try
        {
            EnumChildWindows(parent, &AddHandle, GCHandle.ToIntPtr(gc));
        }
        finally
        {
            gc.Free();
        }

        return handles;
    }

    internal static string GetText(nint hwnd)
    {
        const int max = 1024;
        var buffer = stackalloc char[max];
        var length = GetWindowText(hwnd, buffer, max);
        return length > 0 ? new string(buffer, 0, Math.Min(length, max)) : "";
    }

    internal static string GetClass(nint hwnd)
    {
        const int max = 256;
        var buffer = stackalloc char[max];
        var length = GetClassName(hwnd, buffer, max);
        return length > 0 ? new string(buffer, 0, Math.Min(length, max)) : "";
    }

    internal static int GetProcessId(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        return unchecked((int)pid);
    }

    [UnmanagedCallersOnly]
    private static int AddHandle(nint hwnd, nint state)
    {
        if (GCHandle.FromIntPtr(state).Target is List<nint> list)
        {
            list.Add(hwnd);
        }

        return 1;
    }
}

internal static unsafe partial class SysDwm
{
    internal const int DwmwaCloaked = 14;

    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmGetWindowAttribute(nint hwnd, int attribute, void* value, int size);

    internal static bool IsCloaked(nint hwnd)
    {
        int cloaked = 0;
        return DwmGetWindowAttribute(hwnd, DwmwaCloaked, &cloaked, sizeof(int)) == 0 && cloaked != 0;
    }
}

internal static unsafe partial class SysKernel32
{
    internal const uint ProcessQueryLimitedInformation = 0x1000;

    [LibraryImport("kernel32.dll")]
    internal static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool QueryFullProcessImageName(nint process, uint flags, char* buffer, ref int size);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetProcessTimes(nint process, out long creation, out long exit, out long kernel, out long user);

    [LibraryImport("kernel32.dll")]
    internal static partial uint GetACP();
}

internal static unsafe partial class SysNtDll
{
    internal const int ProcessCommandLineInformation = 60;
    internal const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    internal const int StatusBufferOverflow = unchecked((int)0x80000005);
    internal const int StatusBufferTooSmall = unchecked((int)0xC0000023);

    [LibraryImport("ntdll.dll")]
    internal static partial int NtQueryInformationProcess(nint process, int informationClass, void* buffer, int length, out int returnLength);
}

internal static unsafe partial class SysIpHlp
{
    internal const int AfInet = 2;
    internal const int AfInet6 = 23;
    internal const int TcpTableOwnerPidConnections = 4;
    internal const uint ErrorInsufficientBuffer = 122;

    [LibraryImport("iphlpapi.dll")]
    internal static partial uint GetExtendedTcpTable(void* table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int addressFamily, int tableClass, uint reserved);
}

internal static unsafe partial class SysMpr
{
    internal const int ResourceConnected = 1;
    internal const int ResourceTypeDisk = 1;
    internal const int NoError = 0;
    internal const int ErrorMoreData = 234;
    internal const int ErrorNoMoreItems = 259;

    [LibraryImport("mpr.dll", EntryPoint = "WNetOpenEnumW")]
    internal static partial int WNetOpenEnum(int scope, int type, int usage, void* resource, out nint handle);

    [LibraryImport("mpr.dll", EntryPoint = "WNetEnumResourceW")]
    internal static partial int WNetEnumResource(nint handle, ref int count, void* buffer, ref int bufferSize);

    [LibraryImport("mpr.dll")]
    internal static partial int WNetCloseEnum(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    internal struct NetResource
    {
        public int Scope;
        public int Type;
        public int DisplayType;
        public int Usage;
        public nint LocalName;
        public nint RemoteName;
        public nint Comment;
        public nint Provider;
    }
}

internal static partial class SysWts
{
    internal const int CurrentSession = -1;
    internal const int WtsSessionInfoEx = 25;

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WTSQuerySessionInformation(nint server, int sessionId, int infoClass, out nint buffer, out int bytesReturned);

    [LibraryImport("wtsapi32.dll")]
    internal static partial void WTSFreeMemory(nint memory);
}

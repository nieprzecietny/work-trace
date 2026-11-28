using System.Runtime.InteropServices;

namespace WorkTrace.Capture.Windows.Explorer;

#pragma warning disable SYSLIB1054 // Built-in COM interop ([ComImport]) needs DllImport-style declarations.

/// <summary>Minimal Shell COM surface: ShellWindows -> IShellBrowser -> IFolderView -> folder PIDL.</summary>
internal static class ShellInterop
{
    public static readonly Guid ShellWindowsClsid = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    public static readonly Guid SidTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    public static readonly Guid IidShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    public static readonly Guid IidPersistFolder2 = new("1AC3D9F0-175C-11D1-95BE-00609797EA4F");

    /// <summary>SIGDN_FILESYSPATH: fails for locations outside the file system (This PC, Control Panel, ...).</summary>
    public const uint SigdnFileSysPath = 0x80058000;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHGetNameFromIDList(nint pidl, uint sigdn, out nint name);
}

[ComImport]
[Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IShellWindows
{
    int Count { get; }

    [return: MarshalAs(UnmanagedType.IDispatch)]
    object? Item([In, MarshalAs(UnmanagedType.Struct)] object index);
}

[ComImport]
[Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOleServiceProvider
{
    [PreserveSig]
    int QueryService([In] in Guid service, [In] in Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? result);
}

/// <summary>IShellBrowser vtable up to QueryActiveShellView; later methods are not declared.</summary>
[ComImport]
[Guid("000214E2-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellBrowser
{
    [PreserveSig] int GetWindow(out nint window);
    [PreserveSig] int ContextSensitiveHelp(int enterMode);
    [PreserveSig] int InsertMenusSB(nint shared, nint menuWidths);
    [PreserveSig] int SetMenuSB(nint shared, nint oleMenu, nint activeObject);
    [PreserveSig] int RemoveMenusSB(nint shared);
    [PreserveSig] int SetStatusTextSB(nint text);
    [PreserveSig] int EnableModelessSB(int enable);
    [PreserveSig] int TranslateAcceleratorSB(nint message, ushort id);
    [PreserveSig] int BrowseObject(nint pidl, uint flags);
    [PreserveSig] int GetViewStateStream(uint mode, out nint stream);
    [PreserveSig] int GetControlWindow(uint id, out nint window);
    [PreserveSig] int SendControlMsg(uint id, uint message, nint wParam, nint lParam, out nint result);
    [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out object? shellView);
}

/// <summary>IFolderView vtable up to GetFolder.</summary>
[ComImport]
[Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFolderView
{
    [PreserveSig] int GetCurrentViewMode(out uint mode);
    [PreserveSig] int SetCurrentViewMode(uint mode);
    [PreserveSig] int GetFolder([In] in Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? folder);
}

[ComImport]
[Guid("1AC3D9F0-175C-11D1-95BE-00609797EA4F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPersistFolder2
{
    [PreserveSig] int GetClassID(out Guid classId);
    [PreserveSig] int Initialize(nint pidl);
    [PreserveSig] int GetCurFolder(out nint pidl);
}

#pragma warning restore SYSLIB1054

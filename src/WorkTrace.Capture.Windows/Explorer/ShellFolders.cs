using System.Runtime.InteropServices;
using WorkTrace.Capture.Windows.Uia;

namespace WorkTrace.Capture.Windows.Explorer;

/// <summary>One Explorer window or tab: the shell browser's own window (a tab window on tabbed Explorer) and its folder.</summary>
internal readonly record struct ShellFolderView(nint BrowserWindow, string Path);

/// <summary>
/// Lists the file-system folders shown by Explorer windows and tabs through the ShellWindows automation object.
/// Must run on an STA thread. Every COM object is released and every PIDL / string freed.
/// </summary>
internal static class ShellFolders
{
    private const int MaxViews = 500;

    public static IReadOnlyList<ShellFolderView> GetViews()
    {
        var views = new List<ShellFolderView>();
        object? shellWindowsObject = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ShellInterop.ShellWindowsClsid, throwOnError: false);
            shellWindowsObject = type is null ? null : Activator.CreateInstance(type);
            if (shellWindowsObject is not IShellWindows shellWindows)
            {
                return views;
            }

            var count = Math.Min(shellWindows.Count, MaxViews);
            for (var i = 0; i < count; i++)
            {
                object? item = null;
                try
                {
                    item = shellWindows.Item(i);
                    if (item is not null && TryRead(item, out var view))
                    {
                        views.Add(view);
                    }
                }
                catch (COMException)
                {
                    // A window that closed while being read.
                }
                catch (InvalidCastException)
                {
                }
                finally
                {
                    Release(item);
                }
            }
        }
        catch (COMException)
        {
        }
        finally
        {
            Release(shellWindowsObject);
        }

        return views;
    }

    private static bool TryRead(object item, out ShellFolderView view)
    {
        view = default;
        object? browserObject = null;
        object? shellView = null;
        object? folder = null;
        var pidl = nint.Zero;
        try
        {
            if (item is not IOleServiceProvider provider
                || provider.QueryService(ShellInterop.SidTopLevelBrowser, ShellInterop.IidShellBrowser, out browserObject) != 0
                || browserObject is not IShellBrowser browser)
            {
                return false;
            }

            if (browser.GetWindow(out var window) != 0 || window == 0
                || browser.QueryActiveShellView(out shellView) != 0
                || shellView is not IFolderView folderView
                || folderView.GetFolder(ShellInterop.IidPersistFolder2, out folder) != 0
                || folder is not IPersistFolder2 persistFolder
                || persistFolder.GetCurFolder(out pidl) != 0 || pidl == 0)
            {
                return false;
            }

            if (ShellInterop.SHGetNameFromIDList(pidl, ShellInterop.SigdnFileSysPath, out var namePointer) != 0 || namePointer == 0)
            {
                return false; // Not a file-system location.
            }

            string? path;
            try
            {
                path = Marshal.PtrToStringUni(namePointer);
            }
            finally
            {
                Marshal.FreeCoTaskMem(namePointer);
            }

            if (string.IsNullOrEmpty(path) || !FileUrls.IsWindowsPath(path))
            {
                return false;
            }

            view = new ShellFolderView(window, path);
            return true;
        }
        finally
        {
            if (pidl != 0)
            {
                Marshal.FreeCoTaskMem(pidl);
            }

            Release(folder);
            Release(shellView);
            Release(browserObject);
        }
    }

    private static void Release(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
        {
            Marshal.ReleaseComObject(comObject);
        }
    }
}

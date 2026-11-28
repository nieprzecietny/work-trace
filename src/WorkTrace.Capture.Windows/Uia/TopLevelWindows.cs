using System.Runtime.InteropServices;

namespace WorkTrace.Capture.Windows.Uia;

/// <summary>A visible, unowned top-level window. Title is raw content: in-memory only, never log it.</summary>
internal sealed record TopLevelWindow(nint Handle, string ClassName, string Title, int ProcessId, string ProcessName);

internal static class TopLevelWindows
{
    /// <summary>
    /// Visible, unowned top-level windows whose class passes <paramref name="classFilter"/>. Titles are read only for
    /// windows that pass the filter.
    /// </summary>
    public static IReadOnlyList<TopLevelWindow> Find(Func<string, bool> classFilter, ProcessTable processes)
    {
        var handles = EnumerateHandles();
        var result = new List<TopLevelWindow>();
        foreach (var handle in handles)
        {
            if (!UiNative.IsWindowVisible(handle) || UiNative.GetWindow(handle, UiNative.GwOwner) != 0)
            {
                continue;
            }

            var className = UiNative.GetClassName(handle);
            if (className.Length == 0 || !classFilter(className))
            {
                continue;
            }

            UiNative.GetWindowThreadProcessId(handle, out var processId);
            var title = UiNative.GetWindowText(handle);
            result.Add(new TopLevelWindow(handle, className, title, (int)processId, processes.NameOf((int)processId)));
        }

        return result;
    }

    private static unsafe List<nint> EnumerateHandles()
    {
        var handles = new List<nint>();
        var gcHandle = GCHandle.Alloc(handles);
        try
        {
            UiNative.EnumWindows(&Collect, GCHandle.ToIntPtr(gcHandle));
        }
        finally
        {
            gcHandle.Free();
        }

        return handles;
    }

    [UnmanagedCallersOnly]
    private static int Collect(nint handle, nint state)
    {
        if (GCHandle.FromIntPtr(state).Target is List<nint> list)
        {
            list.Add(handle);
        }

        return 1;
    }
}

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace WorkTrace.Capture.Windows.Office;

/// <summary>
/// Reads the display names of the monikers registered in the Running Object Table. Office registers every open
/// document under a file moniker (its full path) or a URL moniker (cloud documents). Only display names are read:
/// no registered object is bound, so no Office object model is touched. Every COM object is released.
/// </summary>
internal static partial class RunningObjectTable
{
    private const int MaxEntries = 2000;

    public static IReadOnlyList<string> GetDisplayNames()
    {
        var names = new List<string>();
        IRunningObjectTable? table = null;
        IEnumMoniker? enumerator = null;
        IBindCtx? bindContext = null;
        try
        {
            if (GetRunningObjectTable(0, out table) != 0 || table is null
                || CreateBindCtx(0, out bindContext) != 0 || bindContext is null)
            {
                return names;
            }

            table.EnumRunning(out enumerator);
            if (enumerator is null)
            {
                return names;
            }

            var batch = new IMoniker[1];
            while (names.Count < MaxEntries && enumerator.Next(1, batch, 0) == 0)
            {
                var moniker = batch[0];
                batch[0] = null!;
                if (moniker is null)
                {
                    continue;
                }

                try
                {
                    moniker.GetDisplayName(bindContext, null, out var displayName);
                    if (!string.IsNullOrEmpty(displayName))
                    {
                        names.Add(displayName);
                    }
                }
                catch (COMException)
                {
                    // A registration that went away or cannot name itself.
                }
                finally
                {
                    Release(moniker);
                }
            }
        }
        catch (COMException)
        {
            // ROT unavailable: report nothing.
        }
        finally
        {
            Release(enumerator);
            Release(bindContext);
            Release(table);
        }

        return names;
    }

    private static void Release(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
        {
            Marshal.ReleaseComObject(comObject);
        }
    }

#pragma warning disable SYSLIB1054 // Built-in COM interface marshalling (ComTypes) needs DllImport.
    [DllImport("ole32.dll")]
    private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable? table);

    [DllImport("ole32.dll")]
    private static extern int CreateBindCtx(int reserved, out IBindCtx? context);
#pragma warning restore SYSLIB1054
}

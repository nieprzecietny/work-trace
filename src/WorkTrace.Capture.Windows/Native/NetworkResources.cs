using System.Runtime.InteropServices;

namespace WorkTrace.Capture.Windows.SystemNative;

/// <summary>Connected network disk resources (mapped drives and deviceless "net use" connections).</summary>
internal static unsafe class NetworkResources
{
    /// <summary>Remote names (UNC) of every connected disk resource. Empty on failure.</summary>
    internal static List<string> GetConnectedRemoteNames(CollectBudget budget)
    {
        var result = new List<string>();
        if (SysMpr.WNetOpenEnum(SysMpr.ResourceConnected, SysMpr.ResourceTypeDisk, 0, null, out var handle) != SysMpr.NoError)
        {
            return result;
        }

        try
        {
            var size = 16 * 1024;
            var buffer = new byte[size];
            while (!budget.Expired)
            {
                var count = -1;
                var bufferSize = buffer.Length;
                int error;
                fixed (byte* pointer = buffer)
                {
                    error = SysMpr.WNetEnumResource(handle, ref count, pointer, ref bufferSize);
                    if (error == SysMpr.NoError)
                    {
                        var items = (SysMpr.NetResource*)pointer;
                        for (var i = 0; i < count; i++)
                        {
                            if (items[i].RemoteName != 0 && Marshal.PtrToStringUni(items[i].RemoteName) is { Length: > 0 } remote)
                            {
                                result.Add(remote);
                            }
                        }

                        continue;
                    }
                }

                if (error == SysMpr.ErrorMoreData && bufferSize > buffer.Length && bufferSize <= 1 << 20)
                {
                    buffer = new byte[bufferSize];
                    continue;
                }

                break; // ERROR_NO_MORE_ITEMS or a failure
            }
        }
        finally
        {
            SysMpr.WNetCloseEnum(handle);
        }

        return result;
    }
}

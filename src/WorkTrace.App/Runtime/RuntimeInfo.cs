using System.Security.Principal;

namespace WorkTrace.App.Runtime;

/// <summary>Facts about the running process for the diagnostics section. No content.</summary>
/// <param name="DataDirectory">The data directory; for the demo its temporary directory.</param>
public sealed class RuntimeInfo(string dataDirectory, bool isDemo, CaptureEngine? capture = null)
{
    public string DataDirectory { get; } = dataDirectory;

    public bool IsDemo { get; } = isDemo;

    /// <summary>
    /// True when the process runs elevated. Office then hands out document titles only, without paths (the running
    /// object table of a non-elevated Office is not visible across the integrity boundary).
    /// </summary>
    public bool IsElevated { get; } = DetectElevation();

    /// <summary>Per-collector health; empty in demo (no capture loop).</summary>
    public IReadOnlyList<CollectorHealth> CollectorHealth() => capture?.Health() ?? [];

    private static bool DetectElevation()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

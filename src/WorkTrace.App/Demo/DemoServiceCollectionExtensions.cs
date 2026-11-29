using Microsoft.Data.Sqlite;
using WorkTrace.App.Runtime;
using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;

namespace WorkTrace.App.Demo;

/// <summary>Autostart stand-in for demo mode: remembers the toggle, never touches the registry.</summary>
public sealed class NoOpAutostart : IAutostart
{
    public bool IsEnabled { get; private set; }

    public void SetEnabled(bool enabled) => IsEnabled = enabled;
}

/// <summary>
/// The demo's own temporary directory (database and model) under <c>%TEMP%\WorkTrace-demo</c>. Leftovers of earlier
/// demo runs are removed on creation; a directory still in use by another running demo is locked and stays.
/// </summary>
public sealed class DemoEnvironment : IDisposable
{
    public DemoEnvironment(string? root = null)
    {
        Root = root ?? Path.Combine(Path.GetTempPath(), "WorkTrace-demo");
        CleanLeftovers(Root);
        Paths = new DataPaths(Path.Combine(Root, $"{Environment.ProcessId}-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(Paths.Directory);
    }

    public string Root { get; }

    public DataPaths Paths { get; }

    /// <summary>Deletes the demo directory. Call after the host has stopped.</summary>
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        TryDelete(Paths.Directory);
    }

    private static void CleanLeftovers(string root)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (!IsOwnedByRunningProcess(Path.GetFileName(directory)))
            {
                TryDelete(directory);
            }
        }
    }

    /// <summary>Directory names start with the owner's process id; a live owner (another demo) keeps its directory.</summary>
    private static bool IsOwnedByRunningProcess(string name)
    {
        var dash = name.IndexOf('-', StringComparison.Ordinal);
        if (dash <= 0 || !int.TryParse(name.AsSpan(0, dash), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var pid))
        {
            return false;
        }

        if (pid == Environment.ProcessId)
        {
            return true;
        }

        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // In use by a running demo instance (or a scanner); a later run removes it.
        }
    }
}

public static class DemoServiceCollectionExtensions
{
    /// <summary>
    /// Demo mode: the real SQLite stores on a temporary database, the real engines and the real refresher, seeded
    /// with synthetic data (<see cref="DemoSeeder"/>). No collectors, no capture loop, no retention, no registry.
    /// </summary>
    public static IServiceCollection AddWorkTraceDemo(this IServiceCollection services, DemoEnvironment environment)
    {
        services.AddSingleton(environment.Paths);
        services.AddSingleton<IClock, SystemClock>();
        services.AddWorkTraceStorage(environment.Paths.DatabasePath);
        services.AddWorkTraceEngines(environment.Paths.ModelDirectory);
        services.AddWorkTraceJobs(retention: false);
        services.AddSingleton(new RuntimeInfo(environment.Paths.Directory, isDemo: true));
        services.AddSingleton<IAutostart, NoOpAutostart>();
        services.AddSingleton<IConsoleTitleSetup, NoOpConsoleTitleSetup>();
        return services;
    }
}

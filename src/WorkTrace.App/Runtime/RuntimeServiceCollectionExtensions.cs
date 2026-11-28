using WorkTrace.App.Services;
using WorkTrace.Capture.Windows;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Allocation;
using WorkTrace.Core.Signals;
using WorkTrace.Data;
using WorkTrace.Learning;

namespace WorkTrace.App.Runtime;

public static class RuntimeServiceCollectionExtensions
{
    /// <summary>
    /// The real application: SQLite storage in <paramref name="paths"/>, the engines, learning, the collectors, the
    /// capture loop and the background jobs. Requires <see cref="AppMode"/> and is completed by
    /// <c>AddWorkTraceAppServices</c>.
    /// </summary>
    public static IServiceCollection AddWorkTraceRealMode(this IServiceCollection services, DataPaths paths)
    {
        services.AddSingleton(paths);
        services.AddSingleton<IClock, SystemClock>();
        services.AddWorkTraceStorage(paths.DatabasePath);
        services.AddWorkTraceEngines(paths.ModelDirectory);
        services.AddWorkTraceCaptureSystem();
        services.AddWorkTraceCaptureUi();
        services.AddWorkTraceCaptureLoop();
        services.AddWorkTraceJobs(retention: true);
        services.AddSingleton(sp => new RuntimeInfo(paths.Directory, isDemo: false, sp.GetService<CaptureEngine>()));
        services.AddSingleton<IAutostart, RegistryAutostart>();
        return services;
    }

    /// <summary>
    /// The SQLite stores on <paramref name="databasePath"/>, with the tracking store wrapped so a privacy purge also
    /// purges the files (<see cref="CompactingTrackingStore"/>), plus <see cref="DatabaseMaintenance"/>.
    /// The stores' <see cref="TimeProvider"/> follows the registered <see cref="IClock"/>.
    /// </summary>
    public static IServiceCollection AddWorkTraceStorage(this IServiceCollection services, string databasePath)
    {
        services.AddSingleton<TimeProvider>(sp => new ClockTimeProvider(sp.GetRequiredService<IClock>()));
        services.AddWorkTraceData(databasePath);
        services.AddSingleton(new DatabaseMaintenance(databasePath));

        var inner = services.Last(d => d.ServiceType == typeof(ITrackingStore));
        services.Remove(inner);
        services.AddSingleton<ITrackingStore>(sp => new CompactingTrackingStore(
            (ITrackingStore)ActivatorUtilities.CreateInstance(sp, inner.ImplementationType
                ?? throw new InvalidOperationException("The tracking store must be registered by type.")),
            sp.GetRequiredService<DatabaseMaintenance>()));
        return services;
    }

    /// <summary>Allocation engine and summarizer, rule matcher, normalizer, featurizer, pipeline, learning.</summary>
    public static IServiceCollection AddWorkTraceEngines(this IServiceCollection services, string modelDirectory)
    {
        services.AddWorkTraceAllocation();
        services.AddWorkTraceSignals();
        services.AddWorkTraceLearning(modelDirectory);
        return services;
    }

    /// <summary>The capture engine and the hosted service that drives it (real mode only).</summary>
    public static IServiceCollection AddWorkTraceCaptureLoop(this IServiceCollection services)
    {
        services.AddSingleton<CaptureEngine>();
        services.AddHostedService<CaptureService>();
        return services;
    }

    /// <summary>Classification refresh scheduling and learning; retention only for real data.</summary>
    public static IServiceCollection AddWorkTraceJobs(this IServiceCollection services, bool retention)
    {
        services.AddSingleton<LearningJob>();
        if (retention)
        {
            services.AddSingleton<RetentionJob>();
        }

        services.AddHostedService<BackgroundJobScheduler>();
        return services;
    }
}

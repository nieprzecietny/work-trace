using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Allocation;
using WorkTrace.Core.Signals;
using WorkTrace.Learning;

namespace WorkTrace.App.Demo;

/// <summary>Autostart stand-in for demo mode: remembers the toggle, never touches the registry.</summary>
public sealed class NoOpAutostart : IAutostart
{
    public bool IsEnabled { get; private set; }

    public void SetEnabled(bool enabled) => IsEnabled = enabled;
}

public static class DemoServiceCollectionExtensions
{
    /// <summary>
    /// Demo mode: in-memory stores seeded with synthetic data and simple stand-ins for the allocation engine,
    /// the summarizer and the rule matcher. No capture, nothing written to disk or the registry.
    /// </summary>
    public static IServiceCollection AddWorkTraceDemo(this IServiceCollection services)
    {
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton(sp =>
        {
            var db = new InMemoryDatabase();
            DemoSeeder.Seed(db, sp.GetRequiredService<IClock>().UtcNow, TimeZoneInfo.Local);
            return db;
        });
        services.AddInMemoryStores();
        services.AddWorkTraceAllocation();
        services.AddWorkTraceSignals();
        services.AddWorkTraceLearning(Path.Combine(Path.GetTempPath(), "WorkTrace-demo-model"));
        services.AddSingleton<IAutostart, NoOpAutostart>();
        return services;
    }

    /// <summary>The in-memory implementations of every store interface over one shared <see cref="InMemoryDatabase"/>.</summary>
    public static IServiceCollection AddInMemoryStores(this IServiceCollection services)
    {
        services.AddSingleton<ITrackingStore, InMemoryTrackingStore>();
        services.AddSingleton<ITopicStore, InMemoryTopicStore>();
        services.AddSingleton<IRuleStore, InMemoryRuleStore>();
        services.AddSingleton<ILabelStore, InMemoryLabelStore>();
        services.AddSingleton<IAssignmentStore, InMemoryAssignmentStore>();
        services.AddSingleton<ISuggestionStore, InMemorySuggestionStore>();
        services.AddSingleton<IPinStore, InMemoryPinStore>();
        services.AddSingleton<IManualEntryStore, InMemoryManualEntryStore>();
        services.AddSingleton<ISettingsStore, InMemorySettingsStore>();
        return services;
    }
}

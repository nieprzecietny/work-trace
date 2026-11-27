using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkTrace.Core.Abstractions;

namespace WorkTrace.Data;

public static class DataServiceCollectionExtensions
{
    /// <summary>Registers the SQLite implementations of every store plus <see cref="IStorageInitializer"/> as singletons.</summary>
    public static IServiceCollection AddWorkTraceData(this IServiceCollection services, string databasePath)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(new SqliteDatabase(databasePath));
        services.AddSingleton<IStorageInitializer, StorageInitializer>();
        services.AddSingleton<ITrackingStore, TrackingStore>();
        services.AddSingleton<ITopicStore, TopicStore>();
        services.AddSingleton<IRuleStore, RuleStore>();
        services.AddSingleton<ILabelStore, LabelStore>();
        services.AddSingleton<IAssignmentStore, AssignmentStore>();
        services.AddSingleton<ISuggestionStore, SuggestionStore>();
        services.AddSingleton<IPinStore, PinStore>();
        services.AddSingleton<IManualEntryStore, ManualEntryStore>();
        services.AddSingleton<ISettingsStore, SettingsStore>();
        return services;
    }
}

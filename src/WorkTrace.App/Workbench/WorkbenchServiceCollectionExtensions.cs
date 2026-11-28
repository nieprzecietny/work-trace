namespace WorkTrace.App.Workbench;

public static class WorkbenchServiceCollectionExtensions
{
    /// <summary>
    /// Services behind the pages Dziś, Do oznaczenia, Sugestie and Luki. Called from
    /// <c>AddWorkTraceAppServices</c>, so it is available in real and in demo mode.
    /// Requires the stores, the engines, <c>IRuleMatcher</c>, <c>ISignalFeaturizer</c>, <c>IClock</c>,
    /// <c>IAppControl</c>, <c>IReportService</c> and <c>IClassificationRefresher</c>; <c>ISignalGrouper</c> and
    /// <c>ITopicClassifier</c> are used when registered.
    /// </summary>
    public static IServiceCollection AddWorkTraceWorkbench(this IServiceCollection services)
    {
        services.AddSingleton<ISignalLabeler, SignalLabeler>();
        services.AddSingleton<ITopicCatalog, TopicCatalog>();
        services.AddSingleton<ITodayService, TodayService>();
        services.AddSingleton<ITriageService, TriageService>();
        services.AddSingleton<ISuggestionService, SuggestionService>();
        services.AddSingleton<IGapService, GapService>();
        services.AddSingleton<IWorkbenchCounters, WorkbenchCounters>();
        services.AddSingleton<IStorageCompactor>(sp =>
            SqliteStorageCompactor.FindDatabasePath(services, sp) is { } path
                ? new SqliteStorageCompactor(path)
                : new NoOpStorageCompactor());
        return services;
    }
}

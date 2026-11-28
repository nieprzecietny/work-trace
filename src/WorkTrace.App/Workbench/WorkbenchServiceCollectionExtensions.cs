namespace WorkTrace.App.Workbench;

public static class WorkbenchServiceCollectionExtensions
{
    /// <summary>
    /// Services behind the pages Dziś, Do oznaczenia, Sugestie and Luki. Called from
    /// <c>AddWorkTraceAppServices</c>, so it is available in real and in demo mode.
    /// </summary>
    public static IServiceCollection AddWorkTraceWorkbench(this IServiceCollection services)
    {
        return services;
    }
}

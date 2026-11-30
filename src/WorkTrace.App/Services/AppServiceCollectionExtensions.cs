using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkTrace.App.Reports;
using WorkTrace.App.Workbench;

namespace WorkTrace.App.Services;

public static class AppServiceCollectionExtensions
{
    /// <summary>
    /// App-level services on top of the stores and engines: <see cref="IAppControl"/> and <see cref="IReportService"/>.
    /// Requires every store interface, <c>IAllocationEngine</c>, <c>IAllocationSummarizer</c>, <c>IRuleMatcher</c>,
    /// <c>IClock</c> and <see cref="IAutostart"/> to be registered.
    /// </summary>
    public static IServiceCollection AddWorkTraceAppServices(this IServiceCollection services)
    {
        // Not replaced in demo mode: the settings page should show what the installed build would show.
        services.TryAddSingleton<IPackageInfo, Kernel32PackageInfo>();
        // Makes no connection until the user asks for the update check, and none at all in the demo.
        services.TryAddSingleton<IUpdateChecker, GitHubUpdateChecker>();
        services.AddSingleton<AppControlService>();
        services.AddSingleton<IAppControl>(sp => sp.GetRequiredService<AppControlService>());
        services.AddSingleton<IReportService, ReportService>();
        services.AddSingleton<TopicReferences>();
        services.AddSingleton<IClassificationRefresher, ClassificationRefresher>();
        services.AddWorkTraceWorkbench();
        return services;
    }
}

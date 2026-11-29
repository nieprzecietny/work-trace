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
        services.AddSingleton<AppControlService>();
        services.AddSingleton<IAppControl>(sp => sp.GetRequiredService<AppControlService>());
        services.AddSingleton<IReportService, ReportService>();
        services.AddSingleton<TopicReferences>();
        services.AddSingleton<IClassificationRefresher, ClassificationRefresher>();
        services.AddWorkTraceWorkbench();
        return services;
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkTrace.Capture.Windows.Networking;
using WorkTrace.Capture.Windows.Presence;
using WorkTrace.Capture.Windows.Processes;
using WorkTrace.Capture.Windows.TopLevel;
using WorkTrace.Core.Abstractions;

namespace WorkTrace.Capture.Windows;

/// <summary>Registers the system collectors (windows, process, network), the foreground probe and the session monitor.</summary>
public static class SystemCaptureServiceCollectionExtensions
{
    public static IServiceCollection AddWorkTraceCaptureSystem(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // One command-line cache and remote-session enricher shared by the window and process collectors.
        services.TryAddSingleton(_ => new RemoteSessionEnricher(new ProcessInfoCache()));

        services.AddSingleton<ICollector>(provider => new WindowCollector(provider.GetRequiredService<RemoteSessionEnricher>()));
        services.AddSingleton<ICollector>(provider => new ProcessCollector(provider.GetRequiredService<RemoteSessionEnricher>()));
        services.AddSingleton<ICollector, NetworkCollector>();

        services.TryAddSingleton<IForegroundProbe, ForegroundProbe>();
        services.TryAddSingleton<ISessionMonitor, SessionMonitor>();
        return services;
    }
}

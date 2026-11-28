using Microsoft.Extensions.DependencyInjection;
using WorkTrace.Capture.Windows.Browser;
using WorkTrace.Capture.Windows.Explorer;
using WorkTrace.Capture.Windows.Office;
using WorkTrace.Capture.Windows.Terminal;
using WorkTrace.Core.Abstractions;

namespace WorkTrace.Capture.Windows;

/// <summary>Registers the collectors that look inside applications: browser, terminal, Office and Explorer.</summary>
public static class UiCaptureServiceCollectionExtensions
{
    public static IServiceCollection AddWorkTraceCaptureUi(this IServiceCollection services)
    {
        services.AddSingleton<ICollector, BrowserCollector>();
        services.AddSingleton<ICollector, TerminalCollector>();
        services.AddSingleton<ICollector, OfficeCollector>();
        services.AddSingleton<ICollector, ExplorerCollector>();
        return services;
    }
}

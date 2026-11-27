using Microsoft.Extensions.DependencyInjection;
using WorkTrace.Core.Abstractions;

namespace WorkTrace.Capture.Windows.Tests.TopLevel;

public class SystemCaptureRegistrationTests
{
    [Fact]
    public void Registers_three_collectors_probe_and_monitor_as_singletons()
    {
        var services = new ServiceCollection();

        services.AddWorkTraceCaptureSystem();

        Assert.Equal(3, services.Count(descriptor => descriptor.ServiceType == typeof(ICollector)));
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IForegroundProbe));
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(ISessionMonitor));
        Assert.All(services, descriptor => Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime));
    }
}

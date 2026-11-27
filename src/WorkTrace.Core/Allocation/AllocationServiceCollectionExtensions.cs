using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkTrace.Core.Abstractions;

namespace WorkTrace.Core.Allocation;

public static class AllocationServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IAllocationEngine"/> and <see cref="IAllocationSummarizer"/> as singletons.
    /// The span tracker is stateful and is constructed by the host, so it is not registered here.
    /// </summary>
    public static IServiceCollection AddWorkTraceAllocation(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IAllocationEngine, AllocationEngine>();
        services.TryAddSingleton<IAllocationSummarizer, AllocationSummarizer>();
        return services;
    }
}

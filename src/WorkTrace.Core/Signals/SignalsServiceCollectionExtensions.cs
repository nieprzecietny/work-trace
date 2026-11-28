using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Classification;
using WorkTrace.Core.Rules;

namespace WorkTrace.Core.Signals;

public static class SignalsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the rule matcher, signal normalizer (privacy gate), featurizer and classification pipeline as
    /// singletons. The pipeline uses a registered <see cref="IClock"/> when there is one.
    /// </summary>
    public static IServiceCollection AddWorkTraceSignals(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IRuleMatcher, RuleMatcher>();
        services.TryAddSingleton<ISignalNormalizer, SignalNormalizer>();
        services.TryAddSingleton<ISignalFeaturizer, SignalFeaturizer>();
        services.TryAddSingleton<IClassificationPipeline, ClassificationPipeline>();
        return services;
    }
}

using Microsoft.Extensions.DependencyInjection;
using WorkTrace.Core.Abstractions;

namespace WorkTrace.Learning;

public static class LearningServiceCollectionExtensions
{
    /// <summary>Registers the local classifier, rule miner, grouper, context builder and propagator as singletons.</summary>
    public static IServiceCollection AddWorkTraceLearning(this IServiceCollection services, string modelDirectory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelDirectory);

        services.AddSingleton(new LearningOptions { ModelDirectory = modelDirectory });
        services.AddSingleton<ITopicClassifier, TopicClassifier>();
        services.AddSingleton<IRuleMiner, RuleMiner>();
        services.AddSingleton<ISignalGrouper, SignalGrouper>();
        services.AddSingleton<IContextFeatureBuilder, ContextFeatureBuilder>();
        services.AddSingleton<IContextPropagator, ContextPropagator>();
        return services;
    }
}

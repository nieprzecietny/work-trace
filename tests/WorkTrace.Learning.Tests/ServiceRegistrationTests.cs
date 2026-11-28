using Microsoft.Extensions.DependencyInjection;
using WorkTrace.Core.Abstractions;

namespace WorkTrace.Learning.Tests;

public sealed class ServiceRegistrationTests
{
    [Fact]
    public void AddWorkTraceLearning_RegistersEverything_AsSingletons()
    {
        using var dir = new TempDir();
        using var provider = new ServiceCollection().AddWorkTraceLearning(dir.Path).BuildServiceProvider();

        Assert.IsType<TopicClassifier>(provider.GetRequiredService<ITopicClassifier>());
        Assert.IsType<RuleMiner>(provider.GetRequiredService<IRuleMiner>());
        Assert.IsType<SignalGrouper>(provider.GetRequiredService<ISignalGrouper>());
        Assert.IsType<ContextFeatureBuilder>(provider.GetRequiredService<IContextFeatureBuilder>());
        Assert.IsType<ContextPropagator>(provider.GetRequiredService<IContextPropagator>());
        Assert.Same(provider.GetRequiredService<ITopicClassifier>(), provider.GetRequiredService<ITopicClassifier>());
        Assert.Equal(dir.Path, provider.GetRequiredService<LearningOptions>().ModelDirectory);
    }
}

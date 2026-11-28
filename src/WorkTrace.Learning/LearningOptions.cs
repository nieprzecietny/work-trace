namespace WorkTrace.Learning;

/// <summary>Configuration of the local learning components.</summary>
public sealed class LearningOptions
{
    /// <summary>Directory holding the persisted topic model. Created on the first successful training.</summary>
    public required string ModelDirectory { get; init; }
}

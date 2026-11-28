using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Services;

/// <summary>
/// Recomputes the derived assignment table (privacy -> labels -> rules -> model). Call after anything that can
/// change a signal's topic: a new or deleted label, a rule edit, a privacy change, an accepted suggestion.
/// </summary>
public interface IClassificationRefresher
{
    /// <summary>
    /// Runs one classification pass over every stored signal, replaces the stored assignments and stores the new
    /// suggestions. Calls are serialized; safe to call from any thread.
    /// </summary>
    Task RefreshAsync(CancellationToken ct = default);
}

public sealed class ClassificationRefresher(
    ITrackingStore tracking,
    ILabelStore labels,
    IRuleStore rules,
    IAssignmentStore assignments,
    ISuggestionStore suggestions,
    ISettingsStore settings,
    IClassificationPipeline pipeline,
    IServiceProvider services) : IClassificationRefresher
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var input = new ClassificationInput
            {
                Signals = await tracking.GetAllSignalsAsync(ct),
                Labels = await labels.GetAllAsync(ct),
                Rules = await rules.GetAllAsync(ct),
                Settings = await settings.GetAsync(ct),
            };

            var output = pipeline.Classify(input, services.GetService<ITopicClassifier>());
            await assignments.ReplaceAllAsync(output.Assignments, ct);
            foreach (var suggestion in output.Suggestions)
            {
                await suggestions.AddIfNewAsync(suggestion, ct);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}

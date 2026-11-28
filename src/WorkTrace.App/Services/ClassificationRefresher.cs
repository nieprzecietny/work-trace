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

/// <remarks>
/// The model sees the same features it was trained on: the signal's tokens plus its context tokens
/// (<see cref="IContextFeatureBuilder"/>) derived from the spans of the last <see cref="ContextWindow"/>.
/// </remarks>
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
    /// <summary>Span history used for context tokens.</summary>
    public static readonly TimeSpan ContextWindow = TimeSpan.FromDays(30);

    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var signals = await tracking.GetAllSignalsAsync(ct);
            var input = new ClassificationInput
            {
                Signals = signals,
                Labels = await labels.GetAllAsync(ct),
                Rules = await rules.GetAllAsync(ct),
                ContextTokens = await ContextTokensAsync(tracking, services, signals, ct),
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

    /// <summary>Context tokens per signal from the spans of the last <see cref="ContextWindow"/>; empty without a builder.</summary>
    internal static async Task<IReadOnlyDictionary<long, IReadOnlyList<string>>> ContextTokensAsync(
        ITrackingStore tracking, IServiceProvider services, IReadOnlyList<Signal> signals, CancellationToken ct)
    {
        if (services.GetService<IContextFeatureBuilder>() is not { } builder || signals.Count == 0)
        {
            return new Dictionary<long, IReadOnlyList<string>>();
        }

        var now = (services.GetService<IClock>() ?? new SystemClock()).UtcNow;
        var spans = await tracking.GetSpansAsync(now - ContextWindow, now + TimeSpan.FromMinutes(1), ct);
        return builder.Build(signals, spans);
    }
}

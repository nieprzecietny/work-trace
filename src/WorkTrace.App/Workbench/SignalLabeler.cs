using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Workbench;

/// <summary>
/// Labels Business signals with a topic and runs the follow-up every workbench action needs
/// (re-classification, then a <see cref="AppChange.Data"/> notification).
/// </summary>
public interface ISignalLabeler
{
    /// <summary>
    /// Creates an unscoped label (replacing an existing unscoped one), re-classifies and notifies.
    /// The signal must be a Business signal that is not a placeholder; the topic must exist and not be archived.
    /// </summary>
    /// <exception cref="InvalidOperationException">Polish message when the signal or topic cannot be used.</exception>
    Task LabelAsync(long signalId, long topicId, string? note, CancellationToken ct = default);

    /// <summary>Re-classifies every signal and raises <see cref="AppChange.Data"/>.</summary>
    Task RefreshAsync(CancellationToken ct = default);
}

public sealed class SignalLabeler(
    ITrackingStore tracking,
    ITopicStore topics,
    ILabelStore labels,
    IClassificationRefresher refresher,
    IAppControl control) : ISignalLabeler
{
    public async Task LabelAsync(long signalId, long topicId, string? note, CancellationToken ct = default)
    {
        var signal = await tracking.FindSignalAsync(signalId, ct);
        EnsureLabelable(signal, requireBusiness: true);
        await EnsureTopicAsync(topics, topicId, ct);
        await labels.CreateAsync(new Label { SignalId = signalId, TopicId = topicId, Note = TopicForm.Blank(note) }, ct);
        await RefreshAsync(ct);
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await refresher.RefreshAsync(ct);
        await control.NotifyChangedAsync(AppChange.Data, ct);
    }

    /// <summary>Throws a Polish <see cref="InvalidOperationException"/> for a missing, private or placeholder signal.</summary>
    internal static void EnsureLabelable(Signal? signal, bool requireBusiness)
    {
        if (signal is null)
        {
            throw new InvalidOperationException("Ten sygnał już nie istnieje.");
        }

        if (signal.Identity.IsPlaceholder || signal.Privacy == PrivacyClass.Private)
        {
            throw new InvalidOperationException("Sygnałów prywatnych nie można przypisywać ani oznaczać.");
        }

        if (requireBusiness && signal.Privacy != PrivacyClass.Business)
        {
            throw new InvalidOperationException("Temat można przypisać tylko sygnałowi oznaczonemu jako praca.");
        }
    }

    internal static async Task<Topic> EnsureTopicAsync(ITopicStore topics, long topicId, CancellationToken ct)
    {
        var topic = await topics.FindAsync(topicId, ct) ?? throw new InvalidOperationException("Wybrany temat nie istnieje.");
        if (topic.Archived)
        {
            throw new InvalidOperationException("Wybrany temat jest zarchiwizowany.");
        }

        return topic;
    }
}

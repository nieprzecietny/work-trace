using System.Text.Json;
using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Workbench;

public sealed record SignalSuggestionRow(
    long Id,
    long SignalId,
    string SignalName,
    SignalSource Source,
    long TopicId,
    string TopicPath,
    double Confidence,
    string Evidence);

/// <param name="Description">The proposed rule in Polish.</param>
public sealed record RuleSuggestionRow(
    long Id,
    Rule Rule,
    string Description,
    int Support,
    double Purity,
    string Evidence);

/// <param name="TopicId">Proposed topic; null when the user has to pick one.</param>
public sealed record GroupSuggestionRow(
    long Id,
    string Field,
    string Value,
    IReadOnlyList<long> SignalIds,
    IReadOnlyList<string> SampleNames,
    TimeSpan TotalFocused,
    long? TopicId,
    string? TopicPath,
    string Evidence);

/// <param name="ModelLine">"Model wytrenowany …" or "model jeszcze nie wytrenowany".</param>
public sealed record SuggestionsView(
    IReadOnlyList<SignalSuggestionRow> Signals,
    IReadOnlyList<RuleSuggestionRow> Rules,
    IReadOnlyList<GroupSuggestionRow> Groups,
    string ModelLine)
{
    public int Count => Signals.Count + Rules.Count + Groups.Count;
}

/// <summary>Pending suggestions and their decisions. Statuses are set with <see cref="ISuggestionStore.SetStatusAsync"/>.</summary>
public interface ISuggestionService
{
    /// <summary>
    /// Pending suggestions that can still be acted on. AssignSignal suggestions whose signal is gone, is not a
    /// Business signal, or already has a topic, are left pending but not shown; so are suggestions with an
    /// unreadable payload or an archived / missing topic.
    /// </summary>
    Task<SuggestionsView> GetAsync(CancellationToken ct = default);

    /// <summary>Number of suggestions <see cref="GetAsync"/> would show (navigation counter).</summary>
    Task<int> CountAsync(CancellationToken ct = default);

    /// <summary>AssignSignal: an unscoped label ("zaakceptowana sugestia") with the proposed or <paramref name="topicId"/> topic.</summary>
    Task AcceptSignalAsync(long suggestionId, long? topicId = null, CancellationToken ct = default);

    /// <summary>
    /// NewRule: creates the rule from the payload (origin Mined, enabled) and applies it at once, so the signals
    /// it covers have left the triage queue when this returns. Returns the number of signals the rule assigns.
    /// </summary>
    Task<int> AcceptRuleAsync(long suggestionId, CancellationToken ct = default);

    /// <summary>AssignGroup: labels every listed Business signal. Returns the number of labels.</summary>
    Task<int> AcceptGroupAsync(long suggestionId, long? topicId = null, CancellationToken ct = default);

    Task RejectAsync(long suggestionId, CancellationToken ct = default);

    /// <summary>Accepts every shown AssignSignal suggestion with confidence at or above <paramref name="threshold"/>. Returns the count.</summary>
    Task<int> AcceptAllSignalsAsync(double threshold = SuggestionService.BulkThreshold, CancellationToken ct = default);
}

public sealed class SuggestionService(
    ISuggestionStore suggestions,
    ITrackingStore tracking,
    ITopicStore topics,
    ILabelStore labels,
    IRuleStore rules,
    IAssignmentStore assignments,
    IRuleMatcher matcher,
    ISignalLabeler labeler,
    IAppControl control,
    IServiceProvider services) : ISuggestionService
{
    public const double BulkThreshold = 0.90;

    public async Task<SuggestionsView> GetAsync(CancellationToken ct = default)
    {
        var pending = await suggestions.GetAsync(SuggestionStatus.Pending, ct);
        var tree = new TopicTree(await topics.GetAllAsync(ct));
        var signalIds = pending.Where(s => s.SignalId is not null).Select(s => s.SignalId!.Value)
            .Concat(pending.Where(s => s.Kind == SuggestionKind.AssignGroup).SelectMany(s => GroupPayload(s)?.SignalIds ?? []))
            .Distinct()
            .ToList();
        var signals = signalIds.Count == 0
            ? new Dictionary<long, Signal>()
            : (await tracking.GetSignalsAsync(signalIds, ct)).ToDictionary(s => s.Id);
        var resolved = TriageService.UnscopedDispositions(await assignments.GetAllAsync(ct));

        bool Usable(long? topicId) => topicId is { } id && tree.Find(id) is { Archived: false };

        var signalRows = new List<SignalSuggestionRow>();
        var ruleRows = new List<RuleSuggestionRow>();
        var groupRows = new List<GroupSuggestionRow>();
        foreach (var s in pending)
        {
            switch (s.Kind)
            {
                case SuggestionKind.AssignSignal:
                    if (s.SignalId is { } sid && signals.TryGetValue(sid, out var signal) && IsOpenBusiness(signal, resolved) && Usable(s.TopicId))
                    {
                        signalRows.Add(new SignalSuggestionRow(s.Id, sid, signal.DisplayName, signal.Source, s.TopicId!.Value,
                            tree.PathOf(s.TopicId), s.Confidence, s.Evidence));
                    }

                    break;
                case SuggestionKind.NewRule:
                    if (RulePayload(s) is { } rp && rp.Rule.Action == RuleAction.AssignTopic && Usable(rp.Rule.TopicId ?? s.TopicId))
                    {
                        var rule = rp.Rule with { TopicId = rp.Rule.TopicId ?? s.TopicId };
                        ruleRows.Add(new RuleSuggestionRow(s.Id, rule, WorkbenchText.Describe(rule, tree), rp.Support, rp.Purity, s.Evidence));
                    }

                    break;
                case SuggestionKind.AssignGroup:
                    if (GroupPayload(s) is { } gp)
                    {
                        var members = gp.SignalIds.Where(id => signals.TryGetValue(id, out var m) && IsOpenBusiness(m, resolved)).ToList();
                        if (members.Count > 0)
                        {
                            var topicOk = Usable(s.TopicId);
                            groupRows.Add(new GroupSuggestionRow(s.Id, gp.Field, gp.Value, members,
                                members.Take(5).Select(id => signals[id].DisplayName).ToList(),
                                TimeSpan.FromSeconds(gp.TotalFocusedSeconds),
                                topicOk ? s.TopicId : null, topicOk ? tree.PathOf(s.TopicId) : null, s.Evidence));
                        }
                    }

                    break;
            }
        }

        return new SuggestionsView(
            signalRows.OrderByDescending(r => r.Confidence).ThenBy(r => r.Id).ToList(),
            ruleRows.OrderByDescending(r => r.Support).ThenBy(r => r.Id).ToList(),
            groupRows.OrderByDescending(r => r.TotalFocused).ThenBy(r => r.Id).ToList(),
            ModelLine(services.GetService<ITopicClassifier>()));
    }

    public async Task<int> CountAsync(CancellationToken ct = default) => (await GetAsync(ct)).Count;

    public async Task AcceptSignalAsync(long suggestionId, long? topicId = null, CancellationToken ct = default)
    {
        var s = await PendingAsync(suggestionId, SuggestionKind.AssignSignal, ct);
        var topic = topicId ?? s.TopicId ?? throw new InvalidOperationException("Wybierz temat.");
        if (s.SignalId is not { } signalId)
        {
            throw new InvalidOperationException("Sugestia nie wskazuje sygnału.");
        }

        await LabelAcceptedAsync(signalId, topic, ct);
        await suggestions.SetStatusAsync(s.Id, SuggestionStatus.Accepted, ct);
        await labeler.RefreshAsync(ct);
    }

    public async Task<int> AcceptRuleAsync(long suggestionId, CancellationToken ct = default)
    {
        var s = await PendingAsync(suggestionId, SuggestionKind.NewRule, ct);
        var payload = RulePayload(s) ?? throw new InvalidOperationException("Nie można odczytać proponowanej reguły.");
        var rule = payload.Rule with
        {
            Id = 0,
            TopicId = payload.Rule.TopicId ?? s.TopicId,
            Origin = RuleOrigin.Mined,
            Enabled = true,
        };
        if (rule.Action == RuleAction.AssignTopic && rule.TopicId is { } topicId)
        {
            await SignalLabeler.EnsureTopicAsync(topics, topicId, ct);
        }

        if (matcher.Validate(rule) is { } error)
        {
            throw new InvalidOperationException(error);
        }

        var created = await rules.CreateAsync(rule, ct);
        await suggestions.SetStatusAsync(s.Id, SuggestionStatus.Accepted, ct);
        await labeler.RefreshAsync(ct);
        return (await assignments.GetAllAsync(ct)).Count(a => !a.IsScoped && a.RuleId == created.Id);
    }

    public async Task<int> AcceptGroupAsync(long suggestionId, long? topicId = null, CancellationToken ct = default)
    {
        var s = await PendingAsync(suggestionId, SuggestionKind.AssignGroup, ct);
        var payload = GroupPayload(s) ?? throw new InvalidOperationException("Nie można odczytać grupy.");
        var topic = topicId ?? s.TopicId ?? throw new InvalidOperationException("Wybierz temat dla grupy.");
        await SignalLabeler.EnsureTopicAsync(topics, topic, ct);

        var count = 0;
        var ids = payload.SignalIds.Distinct().ToList();
        foreach (var signal in ids.Count == 0 ? [] : await tracking.GetSignalsAsync(ids, ct))
        {
            if (signal.Identity.IsPlaceholder || signal.Privacy != PrivacyClass.Business)
            {
                continue;
            }

            await labels.CreateAsync(new Label { SignalId = signal.Id, TopicId = topic, Note = WorkbenchText.AcceptedNote }, ct);
            count++;
        }

        await suggestions.SetStatusAsync(s.Id, SuggestionStatus.Accepted, ct);
        await labeler.RefreshAsync(ct);
        return count;
    }

    public async Task RejectAsync(long suggestionId, CancellationToken ct = default)
    {
        var s = await suggestions.FindAsync(suggestionId, ct) ?? throw new InvalidOperationException("Ta sugestia już nie istnieje.");
        if (s.Status != SuggestionStatus.Pending)
        {
            return;
        }

        await suggestions.SetStatusAsync(s.Id, SuggestionStatus.Rejected, ct);
        await control.NotifyChangedAsync(AppChange.Data, ct);
    }

    public async Task<int> AcceptAllSignalsAsync(double threshold = BulkThreshold, CancellationToken ct = default)
    {
        var view = await GetAsync(ct);
        var count = 0;
        foreach (var row in view.Signals.Where(r => r.Confidence >= threshold))
        {
            await LabelAcceptedAsync(row.SignalId, row.TopicId, ct);
            await suggestions.SetStatusAsync(row.Id, SuggestionStatus.Accepted, ct);
            count++;
        }

        if (count > 0)
        {
            await labeler.RefreshAsync(ct);
        }

        return count;
    }

    /// <summary>"Model wytrenowany 28.11.2026 14:05: 120 przykładów, 6 tematów, trafność 87% (walidacja krzyżowa)."</summary>
    public static string ModelLine(ITopicClassifier? classifier, TimeZoneInfo? zone = null)
    {
        if (classifier?.Info is not { } info || !classifier.IsReady)
        {
            return "model jeszcze nie wytrenowany";
        }

        var accuracy = info.CrossValidatedAccuracy is { } a
            ? $", trafność {WorkbenchText.Percent(a)} (walidacja krzyżowa)"
            : ", trafność nieznana";
        return $"Model wytrenowany {Fmt.DateTime(info.TrainedUtc, zone)}: {info.Examples} przykładów, {info.Topics} tematów{accuracy}.";
    }

    private async Task LabelAcceptedAsync(long signalId, long topicId, CancellationToken ct)
    {
        SignalLabeler.EnsureLabelable(await tracking.FindSignalAsync(signalId, ct), requireBusiness: true);
        await SignalLabeler.EnsureTopicAsync(topics, topicId, ct);
        await labels.CreateAsync(new Label { SignalId = signalId, TopicId = topicId, Note = WorkbenchText.AcceptedNote }, ct);
    }

    private async Task<Suggestion> PendingAsync(long id, SuggestionKind kind, CancellationToken ct)
    {
        var s = await suggestions.FindAsync(id, ct) ?? throw new InvalidOperationException("Ta sugestia już nie istnieje.");
        if (s.Kind != kind)
        {
            throw new InvalidOperationException("Nieoczekiwany rodzaj sugestii.");
        }

        if (s.Status != SuggestionStatus.Pending)
        {
            throw new InvalidOperationException("Ta sugestia została już rozpatrzona.");
        }

        return s;
    }

    private static bool IsOpenBusiness(Signal signal, Dictionary<long, Disposition> resolved) =>
        !signal.Identity.IsPlaceholder
        && signal.Privacy == PrivacyClass.Business
        && resolved.GetValueOrDefault(signal.Id, Disposition.Unassigned) == Disposition.Unassigned;

    private static NewRulePayload? RulePayload(Suggestion s) => TryRead<NewRulePayload>(s.PayloadJson);

    private static AssignGroupPayload? GroupPayload(Suggestion s) => TryRead<AssignGroupPayload>(s.PayloadJson);

    private static T? TryRead<T>(string json)
        where T : class
    {
        try
        {
            return SuggestionPayload.Deserialize<T>(json);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }
}

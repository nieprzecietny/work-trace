using WorkTrace.App.Services;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Workbench;

/// <summary>A privacy-gate rule offered next to "Prywatne" / "Ignoruj" so the signal is not recorded again.</summary>
/// <param name="Description">Polish, e.g. "domena „news.example”" or "proces „game” (okno)".</param>
public sealed record GateRuleProposal(SignalSource Source, RuleField Field, string Pattern, string Description)
{
    public Rule ToRule(RuleAction action) => new()
    {
        Action = action,
        Source = Source,
        Field = Field,
        Match = MatchType.Equals,
        Pattern = Pattern,
        Origin = RuleOrigin.Manual,
        Enabled = true,
        Note = "z widoku Do oznaczenia",
    };
}

/// <param name="Domain">Domain of a browser tab, when known (offers "cała domena to praca").</param>
/// <param name="Address">
/// Where a browser tab is, shown under its title because titles such as "All workflows" say little: the domain
/// and the path the normalizer kept (values replaced by "{id}"), or the domain alone for a start page.
/// </param>
/// <param name="DaysLeft">Days until an Unknown signal loses its content; null for triaged signals.</param>
public sealed record TriageSignal(
    long SignalId,
    string Name,
    SignalSource Source,
    string Process,
    string? Domain,
    string? Address,
    TimeSpan Focused,
    TimeSpan Present,
    DateTimeOffset LastSeenUtc,
    int? DaysLeft,
    GateRuleProposal? GateRule);

/// <param name="Field">Grouper field: attribute key or "token".</param>
/// <param name="RuleDescription">Polish description of the AssignTopic rule offered for the group; null when none fits.</param>
public sealed record TriageGroup(
    string Field,
    string Value,
    IReadOnlyList<long> SignalIds,
    IReadOnlyList<string> SampleNames,
    TimeSpan TotalFocused,
    string? RuleDescription);

/// <param name="Unknown">Privacy Unknown, most focused time first (at most <see cref="TriageService.MaxRows"/>).</param>
/// <param name="Unassigned">Business signals resolved to Unassigned that were used in the window.</param>
public sealed record TriageView(
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    int RetentionDays,
    IReadOnlyList<TriageSignal> Unknown,
    int UnknownTotal,
    IReadOnlyList<TriageGroup> Groups,
    IReadOnlyList<TriageSignal> Unassigned,
    int UnassignedTotal);

/// <summary>The "Do oznaczenia" queue and every decision that can be taken on it.</summary>
public interface ITriageService
{
    Task<TriageView> GetAsync(CancellationToken ct = default);

    /// <summary>"Praca → temat": Business plus an unscoped label with the "po co / dlaczego" note.</summary>
    Task MarkWorkAsync(long signalId, long topicId, string? note, CancellationToken ct = default);

    /// <summary>"Praca (bez tematu)": Business only; the signal moves to Nieprzypisane.</summary>
    Task MarkWorkWithoutTopicAsync(long signalId, CancellationToken ct = default);

    /// <summary>
    /// "Prywatne": scrubs the signal. With <paramref name="createRule"/> a MarkPrivate gate rule (see
    /// <see cref="TriageService.ProposeGateRule"/>) is created first and every other Unknown signal it matches is
    /// scrubbed too. Returns the number of signals scrubbed.
    /// </summary>
    Task<int> MarkPrivateAsync(long signalId, bool createRule, CancellationToken ct = default);

    /// <summary>"Ignoruj": Ignored; with <paramref name="createRule"/> an Ignore gate rule, applied to other Unknown matches too.</summary>
    Task<int> IgnoreAsync(long signalId, bool createRule, CancellationToken ct = default);

    /// <summary>"Cała domena to praca": a MarkBusiness rule on the domain plus Business for its Unknown signals. Returns that count.</summary>
    Task<int> MarkDomainBusinessAsync(long signalId, CancellationToken ct = default);

    /// <summary>
    /// Labels every listed signal that is still an assignable Business signal and, with <paramref name="createRule"/>,
    /// creates an AssignTopic rule for the group key. Returns the number of labels created.
    /// </summary>
    Task<int> AssignGroupAsync(string field, string value, IReadOnlyList<long> signalIds, long topicId, string? note, bool createRule, CancellationToken ct = default);

    /// <summary>Labels one Business signal.</summary>
    Task AssignAsync(long signalId, long topicId, string? note, CancellationToken ct = default);
}

public sealed class TriageService(
    ITrackingStore tracking,
    ITopicStore topics,
    ILabelStore labels,
    IRuleStore rules,
    IAssignmentStore assignments,
    ISettingsStore settings,
    ISignalFeaturizer featurizer,
    IRuleMatcher matcher,
    ISignalLabeler labeler,
    IClock clock,
    IServiceProvider services) : ITriageService
{
    /// <summary>The queue looks at this many days of usage.</summary>
    public const int WindowDays = 14;

    public const int MaxRows = 150;

    public async Task<TriageView> GetAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var from = now - TimeSpan.FromDays(WindowDays);
        var current = await settings.GetAsync(ct);
        var all = await tracking.GetAllSignalsAsync(ct);
        var usage = (await tracking.GetUsageAsync(from, now, ct)).ToDictionary(u => u.SignalId);
        var resolved = UnscopedDispositions(await assignments.GetAllAsync(ct));

        TimeSpan Focused(long id) => usage.TryGetValue(id, out var u) ? u.Focused : TimeSpan.Zero;

        var unknown = all
            .Where(s => s.Privacy == PrivacyClass.Unknown && !s.Identity.IsPlaceholder)
            .OrderByDescending(s => Focused(s.Id))
            .ThenByDescending(s => s.LastSeenUtc)
            .ToList();

        var unassigned = all
            .Where(s => s.Privacy == PrivacyClass.Business && !s.Identity.IsPlaceholder
                && !SignalSpecificity.IsContextOnly(s.Source)
                && resolved.GetValueOrDefault(s.Id, Disposition.Unassigned) == Disposition.Unassigned
                && usage.ContainsKey(s.Id))
            .OrderByDescending(s => Focused(s.Id))
            .ThenByDescending(s => s.LastSeenUtc)
            .ToList();

        var groups = new List<TriageGroup>();
        if (services.GetService<ISignalGrouper>() is { } grouper && unassigned.Count > 1)
        {
            var byId = unassigned.ToDictionary(s => s.Id);
            var features = unassigned.ToDictionary(s => s.Id, s => featurizer.Build(s));
            foreach (var group in grouper.Group(features, usage))
            {
                var members = group.SignalIds.Where(byId.ContainsKey).ToList();
                if (members.Count < 2)
                {
                    continue;
                }

                var rule = GroupRule(group.Field, group.Value, 0);
                groups.Add(new TriageGroup(
                    group.Field,
                    group.Value,
                    members,
                    members.Take(5).Select(id => byId[id].DisplayName).ToList(),
                    group.TotalFocused,
                    rule is null ? null : $"{Fmt.Field(rule.Field)} {Fmt.Match(rule.Match)} „{rule.Pattern}”"));
            }
        }

        TriageSignal Row(Signal s, int? daysLeft) => new(
            s.Id,
            WorkbenchText.SignalName(s),
            s.Source,
            s.Identity.Process,
            DomainOf(s),
            AddressOf(s),
            Focused(s.Id),
            usage.TryGetValue(s.Id, out var u) ? u.Present : TimeSpan.Zero,
            s.LastSeenUtc,
            daysLeft,
            ProposeGateRule(s));

        return new TriageView(
            from,
            now,
            current.UnknownRetentionDays,
            unknown.Take(MaxRows).Select(s => Row(s, DaysLeft(s, current, now))).ToList(),
            unknown.Count,
            groups,
            unassigned.Take(MaxRows).Select(s => Row(s, null)).ToList(),
            unassigned.Count);
    }

    public async Task MarkWorkAsync(long signalId, long topicId, string? note, CancellationToken ct = default)
    {
        var signal = await tracking.FindSignalAsync(signalId, ct);
        SignalLabeler.EnsureLabelable(signal, requireBusiness: false);
        await SignalLabeler.EnsureTopicAsync(topics, topicId, ct);
        if (signal!.Privacy != PrivacyClass.Business)
        {
            await tracking.SetPrivacyAsync(signalId, PrivacyClass.Business, ct);
        }

        await labels.CreateAsync(new Label { SignalId = signalId, TopicId = topicId, Note = TopicForm.Blank(note) }, ct);
        await labeler.RefreshAsync(ct);
    }

    public async Task MarkWorkWithoutTopicAsync(long signalId, CancellationToken ct = default)
    {
        var signal = await tracking.FindSignalAsync(signalId, ct);
        SignalLabeler.EnsureLabelable(signal, requireBusiness: false);
        await tracking.SetPrivacyAsync(signalId, PrivacyClass.Business, ct);
        await labeler.RefreshAsync(ct);
    }

    public Task<int> MarkPrivateAsync(long signalId, bool createRule, CancellationToken ct = default) =>
        DisposeAsync(signalId, createRule, RuleAction.MarkPrivate, ct);

    public Task<int> IgnoreAsync(long signalId, bool createRule, CancellationToken ct = default) =>
        DisposeAsync(signalId, createRule, RuleAction.Ignore, ct);

    public async Task<int> MarkDomainBusinessAsync(long signalId, CancellationToken ct = default)
    {
        var signal = await tracking.FindSignalAsync(signalId, ct);
        SignalLabeler.EnsureLabelable(signal, requireBusiness: false);
        if (DomainOf(signal!) is not { } domain)
        {
            throw new InvalidOperationException("Ten sygnał nie ma domeny.");
        }

        var rule = new Rule
        {
            Action = RuleAction.MarkBusiness,
            Source = SignalSource.BrowserTab,
            Field = RuleField.Domain,
            Match = MatchType.Equals,
            Pattern = domain,
            Origin = RuleOrigin.Manual,
            Enabled = true,
            Note = "z widoku Do oznaczenia",
        };
        await CreateRuleOnceAsync(rule, ct);

        var count = 0;
        foreach (var other in await tracking.GetAllSignalsAsync(ct))
        {
            if (other.Privacy == PrivacyClass.Unknown && !other.Identity.IsPlaceholder && matcher.IsMatch(rule, featurizer.FactsOf(other)))
            {
                await tracking.SetPrivacyAsync(other.Id, PrivacyClass.Business, ct);
                count++;
            }
        }

        await labeler.RefreshAsync(ct);
        return count;
    }

    public async Task<int> AssignGroupAsync(
        string field, string value, IReadOnlyList<long> signalIds, long topicId, string? note, bool createRule, CancellationToken ct = default)
    {
        await SignalLabeler.EnsureTopicAsync(topics, topicId, ct);
        var count = 0;
        foreach (var signal in await tracking.GetSignalsAsync(signalIds.Distinct().ToList(), ct))
        {
            if (signal.Identity.IsPlaceholder || signal.Privacy != PrivacyClass.Business)
            {
                continue;
            }

            await labels.CreateAsync(new Label { SignalId = signal.Id, TopicId = topicId, Note = TopicForm.Blank(note) }, ct);
            count++;
        }

        if (createRule)
        {
            var rule = GroupRule(field, value, topicId)
                ?? throw new InvalidOperationException("Dla tej grupy nie można utworzyć reguły.");
            if (matcher.Validate(rule) is { } error)
            {
                throw new InvalidOperationException(error);
            }

            await CreateRuleOnceAsync(rule, ct);
        }

        await labeler.RefreshAsync(ct);
        return count;
    }

    public Task AssignAsync(long signalId, long topicId, string? note, CancellationToken ct = default) =>
        labeler.LabelAsync(signalId, topicId, note, ct);

    /// <summary>
    /// The gate rule offered for a signal: the domain for a browser tab that has one, otherwise the process,
    /// restricted to the signal's source (so marking a browser window private does not hide its tabs).
    /// Null for placeholders and signals without either.
    /// </summary>
    public static GateRuleProposal? ProposeGateRule(Signal signal)
    {
        if (signal.Identity.IsPlaceholder)
        {
            return null;
        }

        if (signal.Source == SignalSource.BrowserTab && DomainOf(signal) is { } domain)
        {
            return new GateRuleProposal(SignalSource.BrowserTab, RuleField.Domain, domain, $"domena „{domain}”");
        }

        var process = signal.Identity.Process;
        return string.IsNullOrWhiteSpace(process)
            ? null
            : new GateRuleProposal(signal.Source, RuleField.Process, process, $"proces „{process}” ({Fmt.Source(signal.Source)})");
    }

    /// <summary>
    /// The AssignTopic rule for a grouper key: attribute fields match with Equals, paths with Prefix and a
    /// "token" with Contains on the text. Null for a field no rule can express.
    /// </summary>
    public static Rule? GroupRule(string field, string value, long topicId)
    {
        (RuleField Field, MatchType Match)? shape = field switch
        {
            AttrKeys.Host => (RuleField.Host, MatchType.Equals),
            AttrKeys.Domain => (RuleField.Domain, MatchType.Equals),
            AttrKeys.Share => (RuleField.Share, MatchType.Equals),
            AttrKeys.Session => (RuleField.Session, MatchType.Equals),
            AttrKeys.User => (RuleField.User, MatchType.Equals),
            AttrKeys.Ip => (RuleField.Ip, MatchType.Equals),
            AttrKeys.Adapter => (RuleField.Adapter, MatchType.Equals),
            AttrKeys.Path => (RuleField.Path, MatchType.Prefix),
            "token" => (RuleField.Text, MatchType.Contains),
            _ => null,
        };
        if (shape is not { } s || string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return new Rule
        {
            Action = RuleAction.AssignTopic,
            TopicId = topicId,
            Field = s.Field,
            Match = s.Match,
            Pattern = value.Trim(),
            Origin = RuleOrigin.Manual,
            Enabled = true,
            Note = "z grupy w widoku Do oznaczenia",
        };
    }

    /// <summary>Whole days left before an Unknown signal is collapsed by retention (0 = at the next run).</summary>
    public static int DaysLeft(Signal signal, TrackerSettings settings, DateTimeOffset nowUtc)
    {
        var left = signal.LastSeenUtc + TimeSpan.FromDays(settings.UnknownRetentionDays) - nowUtc;
        return left <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(left.TotalDays);
    }

    internal static string? DomainOf(Signal signal) =>
        signal.Attributes.TryGetValue(AttrKeys.Domain, out var d) && !string.IsNullOrWhiteSpace(d) ? d.Trim() : null;

    /// <summary>The address of a browser tab without its closing slash, else its domain; null for other sources.</summary>
    internal static string? AddressOf(Signal signal)
    {
        if (signal.Source != SignalSource.BrowserTab || signal.Identity.IsPlaceholder)
        {
            return null;
        }

        return signal.Attributes.TryGetValue(AttrKeys.Path, out var path) && !string.IsNullOrWhiteSpace(path)
            ? path.Trim().TrimEnd('/')
            : DomainOf(signal);
    }

    internal static Dictionary<long, Disposition> UnscopedDispositions(IEnumerable<Assignment> all)
    {
        var result = new Dictionary<long, Disposition>();
        foreach (var a in all)
        {
            if (!a.IsScoped)
            {
                result[a.SignalId] = a.Disposition;
            }
        }

        return result;
    }

    private async Task<int> DisposeAsync(long signalId, bool createRule, RuleAction action, CancellationToken ct)
    {
        var signal = await tracking.FindSignalAsync(signalId, ct);
        SignalLabeler.EnsureLabelable(signal, requireBusiness: false);

        var targets = new List<Signal> { signal! };
        if (createRule && ProposeGateRule(signal!) is { } proposal)
        {
            var rule = proposal.ToRule(action);
            await CreateRuleOnceAsync(rule, ct);
            targets.AddRange((await tracking.GetAllSignalsAsync(ct)).Where(other =>
                other.Id != signalId
                && other.Privacy == PrivacyClass.Unknown
                && !other.Identity.IsPlaceholder
                && matcher.IsMatch(rule, featurizer.FactsOf(other))));
        }

        foreach (var target in targets)
        {
            if (action == RuleAction.MarkPrivate)
            {
                await tracking.ScrubSignalAsync(target.Id, ct);
            }
            else
            {
                await tracking.SetPrivacyAsync(target.Id, PrivacyClass.Ignored, ct);
            }
        }

        await labeler.RefreshAsync(ct);
        return targets.Count;
    }

    /// <summary>Creates the rule unless an identical one (action, source, field, match, pattern, topic) exists; enables a disabled twin.</summary>
    private async Task CreateRuleOnceAsync(Rule rule, CancellationToken ct)
    {
        var twin = (await rules.GetAllAsync(ct)).FirstOrDefault(r =>
            r.Action == rule.Action && r.Source == rule.Source && r.Field == rule.Field && r.Match == rule.Match
            && r.TopicId == rule.TopicId && string.Equals(r.Pattern.Trim(), rule.Pattern.Trim(), StringComparison.OrdinalIgnoreCase));
        if (twin is null)
        {
            await rules.CreateAsync(rule, ct);
        }
        else if (!twin.Enabled)
        {
            await rules.UpdateAsync(twin with { Enabled = true }, ct);
        }
    }
}

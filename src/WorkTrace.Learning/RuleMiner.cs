using System.Globalization;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using WorkTrace.Core.Signals;
using MatchType = WorkTrace.Core.Model.MatchType;

namespace WorkTrace.Learning;

/// <summary>
/// Proposes AssignTopic rules from confirmed assignments. Candidate keys: host, domain, share and session
/// (Equals), directory prefixes of the path at every level (Prefix) and informative words of the text
/// (Contains on Text). A key qualifies with at least <see cref="TrackerSettings.RuleMiningMinSupport"/> matching
/// confirmed signals and purity of at least <see cref="TrackerSettings.RuleMiningMinPurity"/>. Per topic only the
/// most general qualifying keys are proposed: a key whose matching signals are a subset of an already proposed
/// key's is suppressed. Keys an existing rule already expresses are never proposed (same field, match and
/// pattern, case-insensitive; or an enabled rule of the same topic matching all of the key's signals of that
/// topic), and neither are keys they cover. Patterns are lower-case: the rule matcher is assumed to be
/// case-insensitive.
/// </summary>
public sealed class RuleMiner : IRuleMiner
{
    public const int MinedRulePriority = 200;

    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    private enum KeyKind
    {
        Domain = 0,
        Share = 1,
        Host = 2,
        Session = 3,
        Path = 4,
        Token = 5,
    }

    private sealed record Candidate(KeyKind Kind, RuleField Field, MatchType Match, string Pattern, int Depth, HashSet<long> Support);

    public IReadOnlyList<Suggestion> Mine(MiningInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var settings = input.Settings;
        var minSupport = Math.Max(1, settings.RuleMiningMinSupport);
        var minPurity = settings.RuleMiningMinPurity;

        var topicOf = ConfirmedTopics(input);
        if (topicOf.Count == 0)
        {
            return [];
        }

        var features = topicOf.Keys.ToDictionary(id => id, id => input.Features[id]);
        var candidates = Candidates(features, minSupport);

        var existing = input.ExistingRules.Where(r => r.Action == RuleAction.AssignTopic).ToList();
        var qualified = new List<(Candidate Candidate, long TopicId, int TopicCount)>();

        // Keys an existing rule already expresses are not proposed, and neither is anything they cover.
        var expressed = new List<(Candidate Candidate, long TopicId)>();
        foreach (var candidate in candidates)
        {
            if (candidate.Support.Count < minSupport)
            {
                continue;
            }

            var best = candidate.Support
                .Select(id => topicOf[id])
                .Where(t => t is not null)
                .GroupBy(t => t!.Value)
                .Select(g => (TopicId: g.Key, Count: g.Count()))
                .OrderByDescending(g => g.Count)
                .ThenBy(g => g.TopicId)
                .FirstOrDefault();
            if (best.Count == 0 || (double)best.Count / candidate.Support.Count < minPurity)
            {
                continue;
            }

            if (IsExpressed(candidate, best.TopicId, existing, features, topicOf))
            {
                expressed.Add((candidate, best.TopicId));
                continue;
            }

            qualified.Add((candidate, best.TopicId, best.Count));
        }

        var accepted = new List<(Candidate Candidate, long TopicId, int TopicCount)>();
        foreach (var item in qualified
                     .OrderByDescending(q => q.Candidate.Support.Count)
                     .ThenBy(q => q.Candidate.Kind)
                     .ThenBy(q => q.Candidate.Depth)
                     .ThenBy(q => q.Candidate.Pattern, StringComparer.Ordinal))
        {
            var covered = accepted.Any(a => a.TopicId == item.TopicId && item.Candidate.Support.IsSubsetOf(a.Candidate.Support))
                || expressed.Any(e => e.TopicId == item.TopicId && item.Candidate.Support.IsSubsetOf(e.Candidate.Support));
            if (!covered)
            {
                accepted.Add(item);
            }
        }

        return accepted.Select(a => ToSuggestion(a.Candidate, a.TopicId, a.TopicCount)).ToList();
    }

    /// <summary>Topic per confirmed signal (unscoped rows); null when its confirmed rows disagree.</summary>
    private static Dictionary<long, long?> ConfirmedTopics(MiningInput input)
    {
        var result = new Dictionary<long, long?>();
        foreach (var a in input.Confirmed)
        {
            if (a.IsScoped || a.Disposition != Disposition.Topic || a.TopicId is not { } topicId
                || a.Method is not (AssignmentMethod.Label or AssignmentMethod.Rule)
                || !input.Features.ContainsKey(a.SignalId))
            {
                continue;
            }

            if (result.TryGetValue(a.SignalId, out var existing) && existing != topicId)
            {
                result[a.SignalId] = null;
            }
            else
            {
                result[a.SignalId] = topicId;
            }
        }

        return result;
    }

    private static List<Candidate> Candidates(Dictionary<long, SignalFeatures> features, int minSupport)
    {
        var result = new List<Candidate>();

        void AddEquals(KeyKind kind, RuleField field, string attr)
        {
            foreach (var group in features
                         .Where(p => p.Value.Attributes.TryGetValue(attr, out var v) && !string.IsNullOrWhiteSpace(v))
                         .GroupBy(p => p.Value.Attributes[attr].Trim().ToLowerInvariant(), StringComparer.Ordinal))
            {
                result.Add(new Candidate(kind, field, MatchType.Equals, group.Key, 0, group.Select(p => p.Key).ToHashSet()));
            }
        }

        AddEquals(KeyKind.Host, RuleField.Host, AttrKeys.Host);
        AddEquals(KeyKind.Domain, RuleField.Domain, AttrKeys.Domain);
        AddEquals(KeyKind.Share, RuleField.Share, AttrKeys.Share);
        AddEquals(KeyKind.Session, RuleField.Session, AttrKeys.Session);

        // Path prefixes by directory level; members re-checked with the real Prefix semantics.
        var prefixes = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
        foreach (var (id, f) in features)
        {
            if (!f.Attributes.TryGetValue(AttrKeys.Path, out var path))
            {
                continue;
            }

            foreach (var prefix in PathPrefixes.Of(path, PathPrefixes.IsDirectory(f)))
            {
                if (!path.Trim().StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!prefixes.TryGetValue(prefix, out var ids))
                {
                    prefixes[prefix] = ids = [];
                }

                ids.Add(id);
            }
        }

        foreach (var (prefix, ids) in prefixes)
        {
            result.Add(new Candidate(KeyKind.Path, RuleField.Path, MatchType.Prefix, prefix, PathPrefixes.Depth(prefix), ids));
        }

        // Informative words of the text; support uses Contains semantics over every confirmed signal.
        var generic = TokenKinds.GenericWords(features.Values);
        var tokenCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var f in features.Values)
        {
            foreach (var token in Tokenizer.Tokenize(f.Text))
            {
                if (TokenKinds.IsKeyWord(token, generic))
                {
                    tokenCounts[token] = tokenCounts.GetValueOrDefault(token) + 1;
                }
            }
        }

        foreach (var (token, count) in tokenCounts)
        {
            if (count < minSupport)
            {
                continue;
            }

            var ids = features.Where(p => p.Value.Text.Contains(token, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).ToHashSet();
            result.Add(new Candidate(KeyKind.Token, RuleField.Text, MatchType.Contains, token, 0, ids));
        }

        return result;
    }

    /// <summary>
    /// True when an existing AssignTopic rule has the same field, match and pattern (any topic, enabled or not),
    /// or an enabled one for the same topic already matches every signal of that topic the candidate matches.
    /// </summary>
    private static bool IsExpressed(Candidate candidate, long topicId, List<Rule> existing,
        Dictionary<long, SignalFeatures> features, Dictionary<long, long?> topicOf)
    {
        foreach (var rule in existing)
        {
            if (rule.Field == candidate.Field && rule.Match == candidate.Match
                && string.Equals(rule.Pattern.Trim(), candidate.Pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var own = candidate.Support.Where(id => topicOf[id] == topicId).ToList();
        foreach (var rule in existing)
        {
            if (rule.Enabled && rule.TopicId == topicId && own.All(id => LocalRuleMatcher.IsMatch(rule, features[id])))
            {
                return true;
            }
        }

        return false;
    }

    private static Suggestion ToSuggestion(Candidate candidate, long topicId, int topicCount)
    {
        var support = candidate.Support.Count;
        var purity = (double)topicCount / support;
        var rule = new Rule
        {
            Action = RuleAction.AssignTopic,
            TopicId = topicId,
            Source = null,
            Field = candidate.Field,
            Match = candidate.Match,
            Pattern = candidate.Pattern,
            Priority = MinedRulePriority,
            Origin = RuleOrigin.Mined,
            Enabled = true,
        };

        var what = candidate.Kind switch
        {
            KeyKind.Host => $"Host „{candidate.Pattern}”",
            KeyKind.Domain => $"Domena „{candidate.Pattern}”",
            KeyKind.Share => $"Udział „{candidate.Pattern}”",
            KeyKind.Session => $"Sesja „{candidate.Pattern}”",
            KeyKind.Path => $"Ścieżka zaczynająca się od „{candidate.Pattern}”",
            _ => $"Tekst zawierający „{candidate.Pattern}”",
        };

        return new Suggestion
        {
            Kind = SuggestionKind.NewRule,
            TopicId = topicId,
            PayloadJson = SuggestionPayload.Serialize(new NewRulePayload(rule, support, purity)),
            Confidence = purity,
            Evidence = string.Format(Polish, "{0}: {1} z {2} potwierdzonych sygnałów należy do tego tematu ({3:P0}).",
                what, topicCount, support, purity),
            DedupKey = DedupKeys.Rule(rule),
        };
    }
}

using System.Globalization;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Learning;

/// <summary>
/// Proposes a topic for an unassigned Business signal when the topic threads focused around its own focused
/// time are dominated by one topic, repeatedly.
/// <list type="bullet">
/// <item>Occasions: the signal's focused spans, joined when closer than <see cref="Window"/>.</item>
/// <item>Evidence of an occasion: focused time of other signals resolved to a topic (label, rule or model; never
/// a propagation) inside the occasion widened by <see cref="Window"/> on both sides; at least
/// <see cref="MinEvidenceSeconds"/> of it, otherwise the occasion does not count.</item>
/// <item>An occasion votes for a topic holding at least <see cref="OccasionDominance"/> of its evidence.</item>
/// <item>A suggestion needs at least <see cref="MinVotes"/> votes for the winner, the winner winning at least
/// <see cref="MinVoteShare"/> of the occasions with evidence, and at least <see cref="MinTimeShare"/> of all
/// evidence time; the confidence is that time share.</item>
/// </list>
/// Suggestions only; nothing is assigned.
/// </summary>
public sealed class ContextPropagator : IContextPropagator
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    public const double MinEvidenceSeconds = 60;
    public const double OccasionDominance = 0.6;
    public const int MinVotes = 3;
    public const double MinVoteShare = 0.75;
    public const double MinTimeShare = 0.7;

    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    public IReadOnlyList<Suggestion> Propose(PropagationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var unscoped = new Dictionary<long, Assignment>();
        var scoped = new Dictionary<long, List<Assignment>>();
        foreach (var a in input.Assignments)
        {
            if (a.IsScoped)
            {
                if (!scoped.TryGetValue(a.SignalId, out var list))
                {
                    scoped[a.SignalId] = list = [];
                }

                list.Add(a);
            }
            else
            {
                unscoped[a.SignalId] = a;
            }
        }

        long? TopicAt(long signalId, DateTimeOffset t)
        {
            Assignment? a = null;
            if (scoped.TryGetValue(signalId, out var list))
            {
                a = list.FirstOrDefault(s => (s.FromUtc is null || s.FromUtc <= t) && (s.ToUtc is null || t < s.ToUtc));
            }

            a ??= unscoped.GetValueOrDefault(signalId);
            return a is { Disposition: Disposition.Topic, TopicId: { } topic }
                   && a.Method is not (AssignmentMethod.Propagation or AssignmentMethod.None)
                ? topic
                : null;
        }

        var focused = input.Spans.Where(s => s.Kind == SpanKind.Focused && s.EndUtc > s.StartUtc).ToList();
        var focusedBySignal = focused.GroupBy(s => s.SignalId).ToDictionary(g => g.Key, g => g.ToList());

        // Evidence spans: focused spans of signals that resolve to a topic somewhere; sorted for range scans.
        var evidenceSignals = unscoped.Keys.Concat(scoped.Keys).ToHashSet();
        var evidence = focused.Where(s => evidenceSignals.Contains(s.SignalId)).OrderBy(s => s.StartUtc).ToArray();
        var evidenceStarts = evidence.Select(s => s.StartUtc).ToArray();
        var maxLength = evidence.Length == 0 ? TimeSpan.Zero : evidence.Max(s => s.Duration);

        var result = new List<Suggestion>();
        foreach (var signal in input.Signals.OrderBy(s => s.Id))
        {
            if (signal.Privacy != PrivacyClass.Business || SignalSpecificity.IsContextOnly(signal.Source) || signal.Identity.IsPlaceholder)
            {
                continue;
            }

            if (unscoped.TryGetValue(signal.Id, out var own) && own.Disposition != Disposition.Unassigned)
            {
                continue;
            }

            if (!focusedBySignal.TryGetValue(signal.Id, out var ownSpans))
            {
                continue;
            }

            var occasions = Intervals.Union(ownSpans.Select(s => new Interval(s.StartUtc, s.EndUtc)), Window);
            var votes = new Dictionary<long, int>();
            var time = new Dictionary<long, double>();
            var occasionsWithEvidence = 0;
            foreach (var occasion in occasions)
            {
                var window = new Interval(occasion.Start - Window, occasion.End + Window);
                var perTopic = new Dictionary<long, double>();
                var from = LowerBound(evidenceStarts, window.Start - maxLength);
                for (var i = from; i < evidence.Length && evidence[i].StartUtc < window.End; i++)
                {
                    var span = evidence[i];
                    if (span.SignalId == signal.Id)
                    {
                        continue;
                    }

                    var start = span.StartUtc > window.Start ? span.StartUtc : window.Start;
                    var end = span.EndUtc < window.End ? span.EndUtc : window.End;
                    if (end <= start || TopicAt(span.SignalId, start + (end - start) / 2) is not { } topic)
                    {
                        continue;
                    }

                    perTopic[topic] = perTopic.GetValueOrDefault(topic) + (end - start).TotalSeconds;
                }

                var total = perTopic.Values.Sum();
                if (total < MinEvidenceSeconds)
                {
                    continue;
                }

                occasionsWithEvidence++;
                foreach (var (topic, seconds) in perTopic)
                {
                    time[topic] = time.GetValueOrDefault(topic) + seconds;
                }

                var top = perTopic.OrderByDescending(p => p.Value).ThenBy(p => p.Key).First();
                if (top.Value / total >= OccasionDominance)
                {
                    votes[top.Key] = votes.GetValueOrDefault(top.Key) + 1;
                }
            }

            if (votes.Count == 0)
            {
                continue;
            }

            var winner = votes.OrderByDescending(v => v.Value).ThenBy(v => v.Key).First();
            var voteShare = (double)winner.Value / occasionsWithEvidence;
            var timeShare = time.GetValueOrDefault(winner.Key) / time.Values.Sum();
            if (winner.Value < MinVotes || voteShare < MinVoteShare || timeShare < MinTimeShare)
            {
                continue;
            }

            result.Add(new Suggestion
            {
                Kind = SuggestionKind.AssignSignal,
                SignalId = signal.Id,
                TopicId = winner.Key,
                Confidence = timeShare,
                Evidence = string.Format(Polish,
                    "W {0} z {1} okresów pracy z tym sygnałem obok dominował ten temat ({2:P0} czasu).",
                    winner.Value, occasionsWithEvidence, timeShare),
                DedupKey = DedupKeys.Assign(signal.Id, winner.Key),
            });
        }

        return result;
    }

    private static int LowerBound(DateTimeOffset[] sorted, DateTimeOffset value)
    {
        int lo = 0, hi = sorted.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (sorted[mid] < value)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }
}

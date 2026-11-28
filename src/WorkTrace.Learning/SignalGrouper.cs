using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using WorkTrace.Core.Signals;

namespace WorkTrace.Learning;

/// <summary>
/// Puts each unassigned signal into at most one group: its strongest key shared with another still ungrouped
/// signal, in the order host, domain, share, session, path (deepest shared directory first), then a rare
/// informative word of the text. Groups have at least two signals and are ordered by total focused time.
/// Context-only signals (VPN, SMB) are not grouped.
/// </summary>
public sealed class SignalGrouper : ISignalGrouper
{
    /// <summary>The token field name of <see cref="SignalGroup.Field"/>.</summary>
    public const string TokenField = "token";

    /// <summary>A word counts as rare when at most this share of the unassigned signals contains it (and at least two do).</summary>
    public const double RareTokenMaxShare = 0.25;

    private static readonly string[] AttributeOrder = [AttrKeys.Host, AttrKeys.Domain, AttrKeys.Share, AttrKeys.Session];

    public IReadOnlyList<SignalGroup> Group(
        IReadOnlyDictionary<long, SignalFeatures> unassigned,
        IReadOnlyDictionary<long, SignalUsage> usage)
    {
        ArgumentNullException.ThrowIfNull(unassigned);
        ArgumentNullException.ThrowIfNull(usage);

        var remaining = unassigned
            .Where(p => !SignalSpecificity.IsContextOnly(p.Value.Source))
            .ToDictionary(p => p.Key, p => p.Value);
        var groups = new List<(string Field, string Value, List<long> Ids)>();

        foreach (var attr in AttributeOrder)
        {
            var byValue = remaining
                .Where(p => p.Value.Attributes.TryGetValue(attr, out var v) && !string.IsNullOrWhiteSpace(v))
                .GroupBy(p => p.Value.Attributes[attr].Trim().ToLowerInvariant(), StringComparer.Ordinal)
                .Where(g => g.Count() >= 2)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .ToList();
            foreach (var group in byValue)
            {
                Take(attr, group.Key, group.Select(p => p.Key));
            }
        }

        // Paths: repeatedly take the deepest directory shared by at least two ungrouped signals.
        while (true)
        {
            var best = remaining
                .Where(p => p.Value.Attributes.ContainsKey(AttrKeys.Path))
                .SelectMany(p => PathPrefixes.Of(p.Value.Attributes[AttrKeys.Path], PathPrefixes.IsDirectory(p.Value))
                    .Select(prefix => (Prefix: prefix, Id: p.Key)))
                .GroupBy(x => x.Prefix, StringComparer.Ordinal)
                .Where(g => g.Count() >= 2)
                .OrderByDescending(g => PathPrefixes.Depth(g.Key))
                .ThenByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.Ordinal)
                .FirstOrDefault();
            if (best is null)
            {
                break;
            }

            Take(AttrKeys.Path, best.Key, best.Select(x => x.Id));
        }

        // Rare informative words: shared by at least two but at most a quarter of all unassigned signals.
        var generic = TokenKinds.GenericWords(unassigned.Values);
        var tokensOf = remaining.ToDictionary(
            p => p.Key,
            p => Tokenizer.Tokenize(p.Value.Text).Where(t => TokenKinds.IsKeyWord(t, generic)).ToHashSet(StringComparer.Ordinal));
        var frequency = unassigned.Values
            .SelectMany(f => Tokenizer.Tokenize(f.Text).Distinct())
            .GroupBy(t => t, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var maxCount = Math.Max(2, (int)Math.Floor(unassigned.Count * RareTokenMaxShare));
        while (true)
        {
            var best = remaining.Keys
                .SelectMany(id => tokensOf[id].Select(t => (Token: t, Id: id)))
                .GroupBy(x => x.Token, StringComparer.Ordinal)
                .Where(g => g.Count() >= 2 && frequency.GetValueOrDefault(g.Key) <= maxCount)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.Ordinal)
                .FirstOrDefault();
            if (best is null)
            {
                break;
            }

            Take(TokenField, best.Key, best.Select(x => x.Id));
        }

        return groups
            .Select(g => new SignalGroup(
                g.Field,
                g.Value,
                g.Ids.Order().ToList(),
                g.Ids.Aggregate(TimeSpan.Zero, (sum, id) => sum + (usage.TryGetValue(id, out var u) ? u.Focused : TimeSpan.Zero))))
            .OrderByDescending(g => g.TotalFocused)
            .ThenByDescending(g => g.SignalIds.Count)
            .ThenBy(g => g.Field, StringComparer.Ordinal)
            .ThenBy(g => g.Value, StringComparer.Ordinal)
            .ToList();

        void Take(string field, string value, IEnumerable<long> ids)
        {
            var list = ids.Distinct().ToList();
            groups.Add((field, value, list));
            foreach (var id in list)
            {
                remaining.Remove(id);
            }
        }
    }
}

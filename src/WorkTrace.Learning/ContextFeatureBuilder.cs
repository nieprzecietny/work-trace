using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Learning;

/// <summary>
/// For every non-context signal: the VPN and SMB-share signals that were present during more than half of its
/// focused time become context tokens <c>vpn:&lt;adapter&gt;</c> and <c>share:&lt;share&gt;</c> (lower-case).
/// A signal that was never focused (an ssh.exe process without a window) is measured over its present time.
/// Signals without any context token are not in the result.
/// </summary>
public sealed class ContextFeatureBuilder : IContextFeatureBuilder
{
    /// <summary>A context signal must cover more than this share of the signal's focused time.</summary>
    public const double MinCoverage = 0.5;

    public IReadOnlyDictionary<long, IReadOnlyList<string>> Build(IReadOnlyList<Signal> signals, IReadOnlyList<Span> spans)
    {
        ArgumentNullException.ThrowIfNull(signals);
        ArgumentNullException.ThrowIfNull(spans);

        var bySignal = spans.GroupBy(s => s.SignalId).ToDictionary(g => g.Key, g => g.ToList());
        List<Interval> UnionOf(long id, SpanKind kind) =>
            bySignal.TryGetValue(id, out var list)
                ? Intervals.Union(list.Where(s => s.Kind == kind).Select(s => new Interval(s.StartUtc, s.EndUtc)))
                : [];

        var contexts = new List<(string Token, List<Interval> Present)>();
        foreach (var signal in signals.Where(s => SignalSpecificity.IsContextOnly(s.Source) && !s.Identity.IsPlaceholder))
        {
            if (ContextToken(signal) is not { } token)
            {
                continue;
            }

            var present = UnionOf(signal.Id, SpanKind.Present);
            if (present.Count > 0)
            {
                contexts.Add((token, present));
            }
        }

        var result = new Dictionary<long, IReadOnlyList<string>>();
        if (contexts.Count == 0)
        {
            return result;
        }

        foreach (var signal in signals.Where(s => !SignalSpecificity.IsContextOnly(s.Source)))
        {
            var basis = UnionOf(signal.Id, SpanKind.Focused);
            if (basis.Count == 0)
            {
                basis = UnionOf(signal.Id, SpanKind.Present);
            }

            var total = Intervals.Total(basis);
            if (total <= TimeSpan.Zero)
            {
                continue;
            }

            var tokens = contexts
                .Where(c => Intervals.Overlap(basis, c.Present).TotalSeconds > total.TotalSeconds * MinCoverage)
                .Select(c => c.Token)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToList();
            if (tokens.Count > 0)
            {
                result[signal.Id] = tokens;
            }
        }

        return result;
    }

    private static string? ContextToken(Signal signal)
    {
        string? Attr(string key) => signal.Attributes.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
        var (prefix, value) = signal.Source switch
        {
            SignalSource.Vpn => ("vpn:", Attr(AttrKeys.Adapter) ?? signal.Identity.Key),
            SignalSource.SmbShare => ("share:", Attr(AttrKeys.Share) ?? signal.Identity.Key),
            _ => ("", null),
        };

        return string.IsNullOrWhiteSpace(value) ? null : prefix + value.Trim().ToLowerInvariant();
    }
}

using System.Net;
using System.Text.RegularExpressions;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Demo;

/// <summary>Demo stand-in for the rule matcher. Case-insensitive; replaced by the real matcher in the integration phase.</summary>
public sealed class SimpleRuleMatcher : IRuleMatcher
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    public bool IsMatch(Rule rule, SignalFacts facts)
    {
        if (rule.Source is { } source && source != facts.Source)
        {
            return false;
        }

        try
        {
            return Candidates(rule.Field, facts).Any(value => Matches(rule.Match, rule.Pattern, value));
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException or FormatException)
        {
            return false;
        }
    }

    public Rule? FirstMatch(IEnumerable<Rule> orderedRules, SignalFacts facts) =>
        orderedRules.FirstOrDefault(r => r.Enabled && IsMatch(r, facts));

    public string? Validate(Rule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Pattern))
        {
            return "Wzorzec nie może być pusty.";
        }

        if (rule.Action == RuleAction.AssignTopic && rule.TopicId is null)
        {
            return "Reguła przypisania wymaga wybrania tematu.";
        }

        if (rule.Action != RuleAction.AssignTopic && rule.TopicId is not null)
        {
            return "Reguła prywatności nie może wskazywać tematu.";
        }

        switch (rule.Match)
        {
            case MatchType.Regex:
                try
                {
                    _ = new Regex(rule.Pattern, RegexOptions.None, RegexTimeout);
                }
                catch (ArgumentException)
                {
                    return "Nieprawidłowe wyrażenie regularne.";
                }

                break;
            case MatchType.Cidr:
                if (rule.Field is not (RuleField.Host or RuleField.Ip))
                {
                    return "Dopasowanie CIDR ma sens tylko dla pól host i IP.";
                }

                if (!TryParseCidr(rule.Pattern, out _, out _))
                {
                    return "Nieprawidłowa podsieć CIDR (np. 10.20.0.0/16).";
                }

                break;
        }

        return null;
    }

    private static IEnumerable<string> Candidates(RuleField field, SignalFacts facts)
    {
        string? Attr(string key) => facts.Attributes.TryGetValue(key, out var v) ? v : null;
        IEnumerable<string?> values = field switch
        {
            RuleField.Any => [facts.Text, facts.Process, .. facts.Attributes.Values],
            RuleField.Text => [facts.Text],
            RuleField.Process => [facts.Process],
            RuleField.Host => [Attr(AttrKeys.Host)],
            RuleField.Domain => [Attr(AttrKeys.Domain)],
            RuleField.Path => [Attr(AttrKeys.Path)],
            RuleField.User => [Attr(AttrKeys.User)],
            RuleField.Session => [Attr(AttrKeys.Session)],
            RuleField.Adapter => [Attr(AttrKeys.Adapter)],
            RuleField.Share => [Attr(AttrKeys.Share)],
            RuleField.Ip => [Attr(AttrKeys.Ip)],
            _ => [],
        };
        return values.Where(v => !string.IsNullOrEmpty(v))!;
    }

    private static bool Matches(MatchType match, string pattern, string value) => match switch
    {
        MatchType.Equals => string.Equals(value, pattern, StringComparison.OrdinalIgnoreCase),
        MatchType.Contains => value.Contains(pattern, StringComparison.OrdinalIgnoreCase),
        MatchType.Prefix => value.StartsWith(pattern, StringComparison.OrdinalIgnoreCase),
        MatchType.Suffix => value.EndsWith(pattern, StringComparison.OrdinalIgnoreCase),
        MatchType.Glob => Regex.IsMatch(value, "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout),
        MatchType.Regex => Regex.IsMatch(value, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout),
        MatchType.Cidr => InCidr(pattern, value),
        _ => false,
    };

    private static bool InCidr(string cidr, string value)
    {
        if (!TryParseCidr(cidr, out var network, out var bits) || !IPAddress.TryParse(value, out var address)
            || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return false;
        }

        var mask = bits == 0 ? 0u : uint.MaxValue << (32 - bits);
        return (ToUInt(address) & mask) == (network & mask);
    }

    private static bool TryParseCidr(string cidr, out uint network, out int bits)
    {
        network = 0;
        bits = 0;
        var parts = cidr.Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var address)
            || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
            || !int.TryParse(parts[1], out bits) || bits is < 0 or > 32)
        {
            return false;
        }

        network = ToUInt(address);
        return true;
    }

    private static uint ToUInt(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }
}

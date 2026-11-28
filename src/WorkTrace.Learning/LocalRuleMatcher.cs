using System.Text.RegularExpressions;
using WorkTrace.Core.Model;
using MatchType = WorkTrace.Core.Model.MatchType;

namespace WorkTrace.Learning;

/// <summary>
/// Minimal, case-insensitive evaluation of a rule against features, used only to decide whether an existing
/// rule already covers a mined pattern. CIDR rules are never treated as matching.
/// </summary>
internal static class LocalRuleMatcher
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    public static bool IsMatch(Rule rule, SignalFeatures f)
    {
        if (rule.Source is { } source && source != f.Source)
        {
            return false;
        }

        return rule.Field switch
        {
            RuleField.Any => Value(f, RuleField.Text) is { } t && Match(rule, t)
                || Match(rule, f.Process)
                || f.Attributes.Values.Any(v => Match(rule, v)),
            _ => Value(f, rule.Field) is { } value && Match(rule, value),
        };
    }

    public static string? Value(SignalFeatures f, RuleField field)
    {
        string? Attr(string key) => f.Attributes.TryGetValue(key, out var v) ? v : null;
        return field switch
        {
            RuleField.Text => f.Text,
            RuleField.Process => f.Process,
            RuleField.Host => Attr(AttrKeys.Host),
            RuleField.Domain => Attr(AttrKeys.Domain),
            RuleField.Path => Attr(AttrKeys.Path),
            RuleField.User => Attr(AttrKeys.User),
            RuleField.Session => Attr(AttrKeys.Session),
            RuleField.Adapter => Attr(AttrKeys.Adapter),
            RuleField.Share => Attr(AttrKeys.Share),
            RuleField.Ip => Attr(AttrKeys.Ip),
            _ => null,
        };
    }

    private static bool Match(Rule rule, string value)
    {
        const StringComparison cmp = StringComparison.OrdinalIgnoreCase;
        try
        {
            return rule.Match switch
            {
                MatchType.Equals => value.Equals(rule.Pattern, cmp),
                MatchType.Contains => value.Contains(rule.Pattern, cmp),
                MatchType.Prefix => value.StartsWith(rule.Pattern, cmp),
                MatchType.Suffix => value.EndsWith(rule.Pattern, cmp),
                MatchType.Glob => Regex.IsMatch(value, "^" + Regex.Escape(rule.Pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout),
                MatchType.Regex => Regex.IsMatch(value, rule.Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout),
                _ => false,
            };
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            return false;
        }
    }
}

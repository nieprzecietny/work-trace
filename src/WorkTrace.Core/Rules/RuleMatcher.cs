using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using WorkTrace.Core.Signals;
using MatchType = WorkTrace.Core.Model.MatchType;

namespace WorkTrace.Core.Rules;

/// <summary>
/// Matches rules against signal facts. All comparisons are case-insensitive (ordinal, culture-invariant).
/// <list type="bullet">
/// <item>Field Any matches the text and every attribute value; Text and Process their own value; the other
/// fields the attribute of the same name. A missing value never matches.</item>
/// <item>Suffix on the Host and Domain fields respects label boundaries: "acme.example" matches
/// "acme.example" and "jira.acme.example" but not "notacme.example". A pattern starting with "." is a plain suffix.</item>
/// <item>Glob: '*' any run, '?' one character, anchored at both ends.</item>
/// <item>Regex: .NET syntax, unanchored, <see cref="RegexTimeout"/> per evaluation; a timeout counts as no match.</item>
/// <item>Cidr: IPv4 "a.b.c.d/n" (a bare address means /32) against Host, Ip (or Any) values; a non-IP value never matches.</item>
/// <item>An empty pattern never matches.</item>
/// </list>
/// Thread-safe; compiled patterns are cached.
/// </summary>
public sealed class RuleMatcher : IRuleMatcher
{
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    public const int MaxPatternLength = 1000;

    private const int MaxCacheEntries = 1024;

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private readonly ConcurrentDictionary<(MatchType Kind, string Pattern), Regex?> cache = new();

    public bool IsMatch(Rule rule, SignalFacts facts)
    {
        if (rule is null || facts is null || string.IsNullOrEmpty(rule.Pattern))
        {
            return false;
        }

        if (rule.Source is { } source && source != facts.Source)
        {
            return false;
        }

        try
        {
            foreach (var value in ValuesOf(rule.Field, facts))
            {
                if (MatchValue(rule, value))
                {
                    return true;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }

        return false;
    }

    public Rule? FirstMatch(IEnumerable<Rule> orderedRules, SignalFacts facts)
    {
        ArgumentNullException.ThrowIfNull(orderedRules);
        foreach (var rule in orderedRules)
        {
            if (rule is { Enabled: true } && IsMatch(rule, facts))
            {
                return rule;
            }
        }

        return null;
    }

    public string? Validate(Rule rule)
    {
        if (rule is null)
        {
            return "Brak reguły.";
        }

        if (!Enum.IsDefined(rule.Action))
        {
            return "Nieznana akcja reguły.";
        }

        if (!Enum.IsDefined(rule.Field))
        {
            return "Nieznane pole reguły.";
        }

        if (!Enum.IsDefined(rule.Match))
        {
            return "Nieznany sposób dopasowania.";
        }

        if (rule.Source is { } source && !Enum.IsDefined(source))
        {
            return "Nieznane źródło sygnału.";
        }

        if (string.IsNullOrWhiteSpace(rule.Pattern))
        {
            return "Wzorzec nie może być pusty.";
        }

        if (rule.Pattern.Length > MaxPatternLength)
        {
            return $"Wzorzec jest za długi (maksymalnie {MaxPatternLength} znaków).";
        }

        if (rule.Action == RuleAction.AssignTopic && rule.TopicId is null or <= 0)
        {
            return "Reguła przypisania musi wskazywać temat.";
        }

        if (rule.Action != RuleAction.AssignTopic && rule.TopicId is not null)
        {
            return "Tylko reguła przypisania może wskazywać temat.";
        }

        switch (rule.Match)
        {
            case MatchType.Regex:
                if (Compile(MatchType.Regex, rule.Pattern) is null)
                {
                    return "Nieprawidłowe wyrażenie regularne.";
                }

                break;
            case MatchType.Cidr:
                if (rule.Field is not (RuleField.Host or RuleField.Ip))
                {
                    return "Dopasowanie CIDR działa tylko dla pól Host i IP.";
                }

                if (!TryParseCidr(rule.Pattern, out _, out _))
                {
                    return "Nieprawidłowy zakres CIDR (oczekiwano np. 10.20.0.0/16).";
                }

                break;
        }

        return null;
    }

    /// <summary>Parses IPv4 CIDR "a.b.c.d/n" (0..32) or a bare address (/32) into network and mask.</summary>
    public static bool TryParseCidr(string? pattern, out uint network, out uint mask)
    {
        network = 0;
        mask = 0;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return false;
        }

        var text = pattern.Trim();
        var slash = text.IndexOf('/');
        var prefix = 32;
        if (slash >= 0)
        {
            var bits = text[(slash + 1)..];
            if (bits.Length is 0 or > 2 || !bits.All(char.IsAsciiDigit)
                || !int.TryParse(bits, NumberStyles.None, CultureInfo.InvariantCulture, out prefix) || prefix > 32)
            {
                return false;
            }

            text = text[..slash];
        }

        if (!SignalText.TryParseIPv4(text, out var address))
        {
            return false;
        }

        mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        network = address & mask;
        return true;
    }

    private static IEnumerable<string> ValuesOf(RuleField field, SignalFacts facts)
    {
        var attributes = facts.Attributes;
        switch (field)
        {
            case RuleField.Any:
                if (!string.IsNullOrEmpty(facts.Text))
                {
                    yield return facts.Text;
                }

                if (attributes is not null)
                {
                    foreach (var value in attributes.Values)
                    {
                        if (!string.IsNullOrEmpty(value))
                        {
                            yield return value;
                        }
                    }
                }

                yield break;
            case RuleField.Text:
                if (!string.IsNullOrEmpty(facts.Text))
                {
                    yield return facts.Text;
                }

                yield break;
            case RuleField.Process:
                if (!string.IsNullOrEmpty(facts.Process))
                {
                    yield return facts.Process;
                }

                yield break;
        }

        var key = AttributeKeyOf(field);
        if (key is not null && attributes is not null && attributes.TryGetValue(key, out var attribute) && !string.IsNullOrEmpty(attribute))
        {
            yield return attribute;
        }
    }

    private static string? AttributeKeyOf(RuleField field) => field switch
    {
        RuleField.Host => AttrKeys.Host,
        RuleField.Domain => AttrKeys.Domain,
        RuleField.Path => AttrKeys.Path,
        RuleField.User => AttrKeys.User,
        RuleField.Session => AttrKeys.Session,
        RuleField.Adapter => AttrKeys.Adapter,
        RuleField.Share => AttrKeys.Share,
        RuleField.Ip => AttrKeys.Ip,
        _ => null,
    };

    private bool MatchValue(Rule rule, string value)
    {
        var pattern = rule.Pattern;
        switch (rule.Match)
        {
            case MatchType.Equals:
                return value.Equals(pattern, StringComparison.OrdinalIgnoreCase);
            case MatchType.Contains:
                return value.Contains(pattern, StringComparison.OrdinalIgnoreCase);
            case MatchType.Prefix:
                return value.StartsWith(pattern, StringComparison.OrdinalIgnoreCase);
            case MatchType.Suffix:
                if (rule.Field is RuleField.Host or RuleField.Domain && pattern[0] != '.')
                {
                    return value.Equals(pattern, StringComparison.OrdinalIgnoreCase)
                        || (value.Length > pattern.Length
                            && value.EndsWith(pattern, StringComparison.OrdinalIgnoreCase)
                            && value[value.Length - pattern.Length - 1] == '.');
                }

                return value.EndsWith(pattern, StringComparison.OrdinalIgnoreCase);
            case MatchType.Glob:
            case MatchType.Regex:
                return Compile(rule.Match, pattern)?.IsMatch(value) ?? false;
            case MatchType.Cidr:
                if (rule.Field is not (RuleField.Host or RuleField.Ip or RuleField.Any))
                {
                    return false;
                }

                return TryParseCidr(pattern, out var network, out var mask)
                    && SignalText.TryParseIPv4(value.Trim(), out var address)
                    && (address & mask) == network;
            default:
                return false;
        }
    }

    private Regex? Compile(MatchType kind, string pattern)
    {
        if (cache.TryGetValue((kind, pattern), out var cached))
        {
            return cached;
        }

        Regex? regex;
        try
        {
            var source = kind == MatchType.Glob ? GlobToRegex(pattern) : pattern;
            regex = new Regex(source, Options, RegexTimeout);
        }
        catch (ArgumentException)
        {
            regex = null;
        }

        if (cache.Count >= MaxCacheEntries)
        {
            cache.Clear();
        }

        cache[(kind, pattern)] = regex;
        return regex;
    }

    private static string GlobToRegex(string glob)
    {
        var builder = new StringBuilder("^", glob.Length + 8);
        var previousStar = false;
        foreach (var ch in glob)
        {
            switch (ch)
            {
                case '*':
                    if (!previousStar)
                    {
                        builder.Append(".*");
                    }

                    previousStar = true;
                    continue;
                case '?':
                    builder.Append('.');
                    break;
                default:
                    builder.Append(Regex.Escape(ch.ToString()));
                    break;
            }

            previousStar = false;
        }

        return builder.Append('$').ToString();
    }
}

using System.Diagnostics;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using WorkTrace.Core.Rules;
using MatchType = WorkTrace.Core.Model.MatchType;

namespace WorkTrace.Core.Tests.Rules;

public sealed class RuleMatcherTests
{
    private readonly RuleMatcher matcher = new();

    private static Rule R(RuleField field, MatchType match, string pattern, SignalSource? source = null, RuleAction action = RuleAction.MarkBusiness, long? topicId = null, long id = 1, bool enabled = true, int priority = 100) => new()
    {
        Id = id,
        Action = action,
        TopicId = topicId,
        Source = source,
        Field = field,
        Match = match,
        Pattern = pattern,
        Enabled = enabled,
        Priority = priority,
    };

    private static SignalFacts Facts(string text = "", string process = "", SignalSource source = SignalSource.Window, params (string Key, string Value)[] attributes) =>
        new(source, process, text, attributes.ToDictionary(pair => pair.Key, pair => pair.Value));

    [Theory]
    [InlineData(MatchType.Equals, "BUDGET 2024.XLSX - EXCEL", true)]
    [InlineData(MatchType.Equals, "Budget", false)]
    [InlineData(MatchType.Contains, "budget 2024", true)]
    [InlineData(MatchType.Contains, "globex", false)]
    [InlineData(MatchType.Prefix, "budget", true)]
    [InlineData(MatchType.Prefix, "excel", false)]
    [InlineData(MatchType.Suffix, "- excel", true)]
    [InlineData(MatchType.Suffix, "budget", false)]
    [InlineData(MatchType.Glob, "budget*excel", true)]
    [InlineData(MatchType.Glob, "budget 20?4.xlsx*", true)]
    [InlineData(MatchType.Glob, "budget", false)]
    [InlineData(MatchType.Glob, "*", true)]
    [InlineData(MatchType.Regex, @"budget\s+\d{4}", true)]
    [InlineData(MatchType.Regex, @"^excel", false)]
    public void Text_match_types_are_case_insensitive(MatchType match, string pattern, bool expected)
    {
        Assert.Equal(expected, matcher.IsMatch(R(RuleField.Text, match, pattern), Facts("Budget 2024.xlsx - Excel")));
    }

    [Fact]
    public void Glob_escapes_regex_characters()
    {
        Assert.True(matcher.IsMatch(R(RuleField.Text, MatchType.Glob, "a+b (c)*"), Facts("A+B (C) [1]")));
        Assert.False(matcher.IsMatch(R(RuleField.Text, MatchType.Glob, "a.b"), Facts("axb")));
        Assert.True(matcher.IsMatch(R(RuleField.Text, MatchType.Glob, "***"), Facts("anything")));
    }

    [Theory]
    [InlineData(RuleField.Host, AttrKeys.Host, "srv-acme-db01")]
    [InlineData(RuleField.Domain, AttrKeys.Domain, "jira.acme.example")]
    [InlineData(RuleField.Path, AttrKeys.Path, @"C:\Clients\Acme")]
    [InlineData(RuleField.User, AttrKeys.User, "jan")]
    [InlineData(RuleField.Session, AttrKeys.Session, "Acme Prod")]
    [InlineData(RuleField.Adapter, AttrKeys.Adapter, "Acme VPN")]
    [InlineData(RuleField.Share, AttrKeys.Share, @"\\fs01\projects")]
    [InlineData(RuleField.Ip, AttrKeys.Ip, "10.20.0.5")]
    public void Attribute_fields_match_their_attribute_only(RuleField field, string key, string value)
    {
        var facts = Facts("unrelated title", "proc", SignalSource.Window, (key, value));

        Assert.True(matcher.IsMatch(R(field, MatchType.Equals, value.ToUpperInvariant()), facts));
        Assert.False(matcher.IsMatch(R(field, MatchType.Equals, "unrelated title"), facts));
        Assert.False(matcher.IsMatch(R(field, MatchType.Equals, value), Facts("unrelated title", "proc", SignalSource.Window, ("other", value))));
    }

    [Fact]
    public void Any_matches_text_and_every_attribute_value()
    {
        var facts = Facts("Budget - Excel", "excel", SignalSource.OfficeDoc, (AttrKeys.Path, @"C:\Clients\Acme\Budget.xlsx"), (AttrKeys.Ext, "xlsx"));

        Assert.True(matcher.IsMatch(R(RuleField.Any, MatchType.Contains, "budget - "), facts));
        Assert.True(matcher.IsMatch(R(RuleField.Any, MatchType.Contains, @"\acme\"), facts));
        Assert.True(matcher.IsMatch(R(RuleField.Any, MatchType.Equals, "XLSX"), facts));
        Assert.False(matcher.IsMatch(R(RuleField.Any, MatchType.Equals, "globex"), facts));
    }

    [Fact]
    public void Process_field()
    {
        Assert.True(matcher.IsMatch(R(RuleField.Process, MatchType.Equals, "MSTSC"), Facts("x", "mstsc")));
        Assert.False(matcher.IsMatch(R(RuleField.Process, MatchType.Equals, "mstsc"), Facts("mstsc", "notepad")));
        Assert.False(matcher.IsMatch(R(RuleField.Process, MatchType.Contains, "a"), Facts("a", "")));
    }

    [Fact]
    public void Source_filter()
    {
        var rule = R(RuleField.Text, MatchType.Contains, "acme", SignalSource.Rdp);

        Assert.True(matcher.IsMatch(rule, Facts("acme", source: SignalSource.Rdp)));
        Assert.False(matcher.IsMatch(rule, Facts("acme", source: SignalSource.Window)));
    }

    [Theory]
    [InlineData("acme.example", "acme.example", true)]
    [InlineData("acme.example", "jira.acme.example", true)]
    [InlineData("acme.example", "JIRA.ACME.EXAMPLE", true)]
    [InlineData("acme.example", "notacme.example", false)]
    [InlineData(".acme.example", "jira.acme.example", true)]
    [InlineData(".acme.example", "acme.example", false)]
    public void Domain_suffix_respects_label_boundaries(string pattern, string domain, bool expected)
    {
        var facts = Facts("t", source: SignalSource.BrowserTab, attributes: [(AttrKeys.Domain, domain)]);

        Assert.Equal(expected, matcher.IsMatch(R(RuleField.Domain, MatchType.Suffix, pattern), facts));
    }

    [Fact]
    public void Plain_suffix_on_other_fields()
    {
        Assert.True(matcher.IsMatch(R(RuleField.Text, MatchType.Suffix, "acme.example"), Facts("notacme.example")));
    }

    [Theory]
    [InlineData("10.20.0.0/16", "10.20.0.0", true)]
    [InlineData("10.20.0.0/16", "10.20.255.255", true)]
    [InlineData("10.20.0.0/16", "10.21.0.0", false)]
    [InlineData("10.20.0.0/16", "10.19.255.255", false)]
    [InlineData("10.20.5.7/16", "10.20.200.1", true)]
    [InlineData("192.168.1.10/32", "192.168.1.10", true)]
    [InlineData("192.168.1.10/32", "192.168.1.11", false)]
    [InlineData("192.168.1.10", "192.168.1.10", true)]
    [InlineData("192.168.1.0/31", "192.168.1.1", true)]
    [InlineData("192.168.1.0/31", "192.168.1.2", false)]
    [InlineData("0.0.0.0/0", "203.0.113.9", true)]
    [InlineData("10.0.0.0/8", "srv-acme-db01", false)]
    [InlineData("10.0.0.0/8", "10.1", false)]
    [InlineData("10.0.0.0/8", "10.1.2.3:3389", false)]
    [InlineData("10.0.0.0/8", "10.1.2.256", false)]
    [InlineData("10.0.0.0/8", "fd00::1", false)]
    [InlineData("10.0.0.0/33", "10.1.2.3", false)]
    [InlineData("10.0.0/8", "10.1.2.3", false)]
    [InlineData("garbage", "10.1.2.3", false)]
    public void Cidr(string pattern, string value, bool expected)
    {
        var facts = Facts("t", source: SignalSource.Rdp, attributes: [(AttrKeys.Host, value), (AttrKeys.Ip, value)]);

        Assert.Equal(expected, matcher.IsMatch(R(RuleField.Host, MatchType.Cidr, pattern), facts));
        Assert.Equal(expected, matcher.IsMatch(R(RuleField.Ip, MatchType.Cidr, pattern), facts));
    }

    [Fact]
    public void Cidr_on_a_non_ip_field_never_matches()
    {
        Assert.False(matcher.IsMatch(R(RuleField.Text, MatchType.Cidr, "10.0.0.0/8"), Facts("10.1.2.3")));
    }

    [Fact]
    public void Invalid_regex_never_matches_and_does_not_throw()
    {
        var rule = R(RuleField.Text, MatchType.Regex, "([a-z");

        Assert.False(matcher.IsMatch(rule, Facts("abc")));
        Assert.False(matcher.IsMatch(rule, Facts("abc")));
        Assert.NotNull(matcher.Validate(rule));
    }

    [Fact]
    public void Catastrophic_regex_hits_the_timeout_and_does_not_match()
    {
        var rule = R(RuleField.Text, MatchType.Regex, @"^(\w+\s?)*$");
        var evil = new string('a', 5000) + "!";

        var watch = Stopwatch.StartNew();
        var result = matcher.IsMatch(rule, Facts(evil));
        watch.Stop();

        Assert.False(result);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
        Assert.True(matcher.IsMatch(rule, Facts("short words only")));
    }

    [Fact]
    public void Empty_pattern_never_matches()
    {
        foreach (var match in Enum.GetValues<MatchType>())
        {
            Assert.False(matcher.IsMatch(R(RuleField.Any, match, ""), Facts("anything", "proc")));
        }
    }

    [Fact]
    public void Missing_values_never_match()
    {
        Assert.False(matcher.IsMatch(R(RuleField.Host, MatchType.Glob, "*"), Facts("title")));
        Assert.False(matcher.IsMatch(R(RuleField.Text, MatchType.Glob, "*"), Facts("")));
    }

    [Fact]
    public void Is_match_ignores_enabled_but_first_match_skips_disabled()
    {
        var disabled = R(RuleField.Text, MatchType.Contains, "acme", id: 1, enabled: false);
        var second = R(RuleField.Text, MatchType.Contains, "acme", id: 2);
        var third = R(RuleField.Text, MatchType.Contains, "acme", id: 3);

        Assert.True(matcher.IsMatch(disabled, Facts("acme")));
        Assert.Same(second, matcher.FirstMatch([disabled, second, third], Facts("acme")));
        Assert.Null(matcher.FirstMatch([disabled], Facts("acme")));
        Assert.Null(matcher.FirstMatch([], Facts("acme")));
    }

    [Fact]
    public void Validate_accepts_well_formed_rules()
    {
        Assert.Null(matcher.Validate(R(RuleField.Domain, MatchType.Suffix, "acme.example", action: RuleAction.MarkPrivate)));
        Assert.Null(matcher.Validate(R(RuleField.Host, MatchType.Cidr, "10.20.0.0/16", action: RuleAction.Ignore)));
        Assert.Null(matcher.Validate(R(RuleField.Ip, MatchType.Cidr, "10.20.0.5", action: RuleAction.Ignore)));
        Assert.Null(matcher.Validate(R(RuleField.Text, MatchType.Regex, @"^ACME-\d+", action: RuleAction.AssignTopic, topicId: 4)));
        Assert.Null(matcher.Validate(R(RuleField.Path, MatchType.Glob, @"C:\Clients\Acme\*", action: RuleAction.AssignTopic, topicId: 4)));
    }

    public static TheoryData<Rule, string> InvalidRules() => new()
    {
        { R(RuleField.Text, MatchType.Contains, ""), "pusty" },
        { R(RuleField.Text, MatchType.Contains, "   "), "pusty" },
        { R(RuleField.Text, MatchType.Contains, new string('x', 1001)), "za długi" },
        { R(RuleField.Text, MatchType.Contains, "acme", action: RuleAction.AssignTopic), "temat" },
        { R(RuleField.Text, MatchType.Contains, "acme", action: RuleAction.AssignTopic, topicId: 0), "temat" },
        { R(RuleField.Text, MatchType.Contains, "acme", action: RuleAction.MarkPrivate, topicId: 3), "temat" },
        { R(RuleField.Text, MatchType.Regex, "(unclosed"), "wyrażenie regularne" },
        { R(RuleField.Text, MatchType.Regex, "a{2,1}"), "wyrażenie regularne" },
        { R(RuleField.Domain, MatchType.Cidr, "10.0.0.0/8"), "CIDR" },
        { R(RuleField.Host, MatchType.Cidr, "10.0.0.0/40"), "CIDR" },
        { R(RuleField.Ip, MatchType.Cidr, "srv01"), "CIDR" },
        { R((RuleField)99, MatchType.Equals, "x"), "pole" },
        { R(RuleField.Text, (MatchType)99, "x"), "dopasowania" },
        { R(RuleField.Text, MatchType.Equals, "x", action: (RuleAction)99), "akcja" },
        { R(RuleField.Text, MatchType.Equals, "x", source: (SignalSource)99), "źródło" },
    };

    [Theory]
    [MemberData(nameof(InvalidRules))]
    public void Validate_returns_a_polish_message(Rule rule, string fragment)
    {
        var message = matcher.Validate(rule);

        Assert.NotNull(message);
        Assert.Contains(fragment, message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Matcher_is_safe_under_concurrency()
    {
        var rules = Enumerable.Range(0, 200).Select(i => R(RuleField.Text, MatchType.Regex, $"acme-{i}$")).ToList();

        Parallel.For(0, 2000, i =>
        {
            var rule = rules[i % rules.Count];
            Assert.True(matcher.IsMatch(rule, Facts($"ACME-{i % rules.Count}")));
        });
    }
}

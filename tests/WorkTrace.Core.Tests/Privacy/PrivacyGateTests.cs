using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using WorkTrace.Core.Privacy;
using WorkTrace.Core.Rules;
using WorkTrace.Core.Signals;
using static WorkTrace.Core.Tests.Signals.NormalizerKit;
using MatchType = WorkTrace.Core.Model.MatchType;

namespace WorkTrace.Core.Tests.Privacy;

public sealed class PrivacyGateTests
{
    private static Rule Gate(RuleAction action, RuleField field, MatchType match, string pattern, SignalSource? source = null, long id = 1, bool enabled = true) => new()
    {
        Id = id,
        Action = action,
        Field = field,
        Match = match,
        Pattern = pattern,
        Source = source,
        Enabled = enabled,
    };

    private static PrivacyPolicy Policy(params Rule[] rules) => new(rules, false);

    private static RawSignal JiraTab() =>
        Raw(SignalSource.BrowserTab, "chrome", "ACME-1 - Jira - Google Chrome", (AttrKeys.Url, "https://jira.acme.example/browse/ACME-1"));

    public static TheoryData<RawSignal> AllSources() =>
    [
        Raw(SignalSource.Window, "notepad", "acme.txt - Notepad"),
        Raw(SignalSource.BrowserTab, "chrome", "Acme - Google Chrome", (AttrKeys.Url, "https://acme.example/")),
        Raw(SignalSource.TerminalTab, "windowsterminal", "jan@srv-acme-web01: ~"),
        Raw(SignalSource.Rdp, "mstsc", "srv-acme-db01 - Remote Desktop Connection"),
        Raw(SignalSource.Ssh, "putty", "srv-acme-web01 - PuTTY"),
        Raw(SignalSource.OfficeDoc, "excel", "Budget.xlsx - Excel", (AttrKeys.Path, @"C:\Clients\Acme\Budget.xlsx")),
        Raw(SignalSource.ExplorerPath, "explorer", "", (AttrKeys.Path, @"C:\Clients\Acme")),
        Raw(SignalSource.Vpn, "", "Acme VPN"),
        Raw(SignalSource.SmbShare, "", @"\\fs01\acme"),
    ];

    [Theory]
    [MemberData(nameof(AllSources))]
    public void Private_mode_turns_every_signal_into_the_placeholder(RawSignal raw)
    {
        AssertPlaceholder(Normalizer.Normalize(raw, new PrivacyPolicy([], PrivateMode: true)), raw.Source);
    }

    [Theory]
    [MemberData(nameof(AllSources))]
    public void Private_window_flag_turns_the_signal_into_the_placeholder(RawSignal raw)
    {
        var placeholder = Normalizer.Normalize(raw with { IsPrivateWindow = true, IsActiveInWindow = false }, PrivacyPolicy.Empty);

        AssertPlaceholder(placeholder, raw.Source);
        Assert.False(placeholder!.IsActiveInWindow);
    }

    [Theory]
    [MemberData(nameof(AllSources))]
    public void Private_mode_wins_over_a_business_rule(RawSignal raw)
    {
        var policy = new PrivacyPolicy([Gate(RuleAction.MarkBusiness, RuleField.Any, MatchType.Contains, "a")], PrivateMode: true);

        AssertPlaceholder(Normalizer.Normalize(raw, policy), raw.Source);
    }

    [Theory]
    [InlineData(SignalSource.BrowserTab, "chrome", "Wyniki - Google Chrome (Incognito)")]
    [InlineData(SignalSource.BrowserTab, "chrome", "Wyniki - Google Chrome (Tryb incognito)")]
    [InlineData(SignalSource.BrowserTab, "msedge", "Wyniki - InPrivate - Microsoft\u200B Edge")]
    [InlineData(SignalSource.BrowserTab, "msedge", "Wyniki i 2 inne strony - [InPrivate] - Microsoft Edge")]
    [InlineData(SignalSource.BrowserTab, "firefox", "Wyniki — Mozilla Firefox Private Browsing")]
    [InlineData(SignalSource.BrowserTab, "firefox", "Wyniki — Mozilla Firefox — Prywatne przeglądanie")]
    [InlineData(SignalSource.Window, "chrome", "Wyniki - Google Chrome (Incognito)")]
    [InlineData(SignalSource.Window, "firefox", "Wyniki — Przeglądanie prywatne — Mozilla Firefox")]
    public void Private_browsing_title_marker_turns_the_signal_into_the_placeholder(SignalSource source, string process, string title)
    {
        AssertPlaceholder(Normalizer.Normalize(Raw(source, process, title, (AttrKeys.Url, "https://lab.example/")), PrivacyPolicy.Empty), source);
    }

    [Fact]
    public void Mark_private_domain_rule_gives_the_placeholder()
    {
        var policy = Policy(Gate(RuleAction.MarkPrivate, RuleField.Domain, MatchType.Suffix, "acme.example"));

        AssertPlaceholder(Normalizer.Normalize(JiraTab(), policy), SignalSource.BrowserTab);
    }

    [Fact]
    public void Mark_private_rule_on_the_raw_title_hides_a_browser_window()
    {
        // The stored browser Window signal has a generic display name, but the gate still sees the raw title.
        var policy = Policy(Gate(RuleAction.MarkPrivate, RuleField.Text, MatchType.Contains, "wyniki badań"));
        var raw = Raw(SignalSource.Window, "chrome", "Wyniki badań - Google Chrome");

        AssertPlaceholder(Normalizer.Normalize(raw, policy), SignalSource.Window);
    }

    [Fact]
    public void Gate_text_is_the_raw_title()
    {
        var policy = Policy(Gate(RuleAction.Ignore, RuleField.Text, MatchType.Suffix, "- Google Chrome"));

        Assert.Equal(PrivacyClass.Ignored, Normalize(JiraTab(), policy).Privacy);
    }

    [Fact]
    public void Ignore_rule_keeps_content_with_privacy_ignored()
    {
        var policy = Policy(Gate(RuleAction.Ignore, RuleField.Domain, MatchType.Equals, "jira.acme.example"));

        var signal = Normalize(JiraTab(), policy);

        Assert.Equal(PrivacyClass.Ignored, signal.Privacy);
        Assert.Equal("jira.acme.example", signal.Attr(AttrKeys.Domain));
    }

    [Fact]
    public void Mark_business_rule_promotes_a_browser_tab()
    {
        var policy = Policy(Gate(RuleAction.MarkBusiness, RuleField.Domain, MatchType.Suffix, "acme.example"));

        Assert.Equal(PrivacyClass.Business, Normalize(JiraTab(), policy).Privacy);
    }

    [Fact]
    public void Mark_business_rule_promotes_a_window_by_process()
    {
        var policy = Policy(Gate(RuleAction.MarkBusiness, RuleField.Process, MatchType.Equals, "NOTEPAD"));

        Assert.Equal(PrivacyClass.Business, Normalize(Raw(SignalSource.Window, "notepad.exe", "acme.txt - Notepad"), policy).Privacy);
    }

    [Theory]
    [MemberData(nameof(AllSources))]
    public void Hybrid_default_without_a_matching_rule(RawSignal raw)
    {
        var expected = raw.Source is SignalSource.Window or SignalSource.BrowserTab ? PrivacyClass.Unknown : PrivacyClass.Business;

        Assert.Equal(expected, Normalize(raw).Privacy);
        Assert.Equal(expected, Normalize(raw, Policy(Gate(RuleAction.MarkPrivate, RuleField.Text, MatchType.Equals, "no such title"))).Privacy);
    }

    [Theory]
    [MemberData(nameof(AllSources))]
    public void Mark_private_rule_on_any_source_gives_its_placeholder(RawSignal raw)
    {
        var policy = Policy(Gate(RuleAction.MarkPrivate, RuleField.Any, MatchType.Regex, "acme|budget"));

        AssertPlaceholder(Normalizer.Normalize(raw, policy), raw.Source);
    }

    [Fact]
    public void First_matching_rule_wins()
    {
        var policy = Policy(
            Gate(RuleAction.Ignore, RuleField.Domain, MatchType.Suffix, "acme.example", id: 1),
            Gate(RuleAction.MarkPrivate, RuleField.Domain, MatchType.Suffix, "acme.example", id: 2));

        Assert.Equal(PrivacyClass.Ignored, Normalize(JiraTab(), policy).Privacy);
    }

    [Fact]
    public void Disabled_rule_is_skipped()
    {
        var policy = Policy(
            Gate(RuleAction.MarkPrivate, RuleField.Domain, MatchType.Suffix, "acme.example", id: 1, enabled: false),
            Gate(RuleAction.MarkBusiness, RuleField.Domain, MatchType.Suffix, "acme.example", id: 2));

        Assert.Equal(PrivacyClass.Business, Normalize(JiraTab(), policy).Privacy);
    }

    [Fact]
    public void Assign_topic_rules_are_not_gate_rules()
    {
        var assign = Gate(RuleAction.AssignTopic, RuleField.Domain, MatchType.Suffix, "acme.example") with { TopicId = 7 };
        var policy = Policy(assign, Gate(RuleAction.Ignore, RuleField.Domain, MatchType.Suffix, "acme.example", id: 2));

        Assert.Equal(PrivacyClass.Ignored, Normalize(JiraTab(), policy).Privacy);
    }

    [Fact]
    public void Source_filter_restricts_a_gate_rule()
    {
        var onlyWindows = Policy(Gate(RuleAction.MarkPrivate, RuleField.Any, MatchType.Contains, "acme", SignalSource.Window));

        Assert.Equal(PrivacyClass.Unknown, Normalize(JiraTab(), onlyWindows).Privacy);
        AssertPlaceholder(Normalizer.Normalize(Raw(SignalSource.Window, "notepad", "acme.txt - Notepad"), onlyWindows), SignalSource.Window);
    }

    [Fact]
    public void Gate_rules_see_attributes_parsed_from_the_command_line()
    {
        var policy = Policy(Gate(RuleAction.Ignore, RuleField.Host, MatchType.Cidr, "10.20.0.0/16"));
        var raw = Raw(SignalSource.Ssh, "ssh", "", (AttrKeys.CommandLine, "ssh admin@10.20.0.7"));

        Assert.Equal(PrivacyClass.Ignored, Normalize(raw, policy).Privacy);
    }

    [Fact]
    public void Gate_rules_never_see_the_raw_url_or_command_line()
    {
        var tab = Raw(SignalSource.BrowserTab, "chrome", "ACME-1 - Jira - Google Chrome",
            (AttrKeys.Url, "https://jira.acme.example/browse/ACME-1?filter=4711#comment-9"));

        foreach (var pattern in new[] { "https://", "filter=4711", "comment-9", "ACME-1?" })
        {
            var policy = Policy(Gate(RuleAction.MarkPrivate, RuleField.Any, MatchType.Contains, pattern));

            Assert.Equal(PrivacyClass.Unknown, Normalize(tab, policy).Privacy);
        }
    }

    [Fact]
    public void Gate_rules_see_the_address_of_a_tab()
    {
        var hidden = Policy(Gate(RuleAction.MarkPrivate, RuleField.Path, MatchType.Prefix, "jira.acme.example/browse/"));
        var work = Policy(Gate(RuleAction.MarkBusiness, RuleField.Path, MatchType.Prefix, "jira.acme.example/browse/"));
        var elsewhere = Policy(Gate(RuleAction.MarkPrivate, RuleField.Path, MatchType.Prefix, "jira.acme.example/secure/"));

        AssertPlaceholder(Normalizer.Normalize(JiraTab(), hidden), SignalSource.BrowserTab);
        Assert.Equal(PrivacyClass.Business, Normalize(JiraTab(), work).Privacy);
        Assert.Equal(PrivacyClass.Unknown, Normalize(JiraTab(), elsewhere).Privacy);
    }

    [Fact]
    public void Noise_is_dropped_before_the_gate()
    {
        var policy = Policy(Gate(RuleAction.MarkBusiness, RuleField.Any, MatchType.Glob, "*"));

        Assert.Null(Normalizer.Normalize(Raw(SignalSource.Window, "notepad", ""), policy));
    }

    [Theory]
    [InlineData("https://online.mbank.pl/pl#/dashboard", true)]
    [InlineData("https://www.ipko.pl/", true)]
    [InlineData("https://mail.google.com/mail/u/0/#inbox", true)]
    [InlineData("https://www.facebook.com/messages", true)]
    [InlineData("https://pacjent.gov.pl/", true)]
    [InlineData("https://notmbank.pl/", false)]
    [InlineData("https://jira.acme.example/", false)]
    public void Builtin_rules_hide_personal_domains(string url, bool isPrivate)
    {
        var policy = new PrivacyPolicy(BuiltinRules.All, false);
        var signal = Normalizer.Normalize(Raw(SignalSource.BrowserTab, "chrome", "Strona - Google Chrome", (AttrKeys.Url, url)), policy);

        Assert.NotNull(signal);
        Assert.Equal(isPrivate, signal.Privacy == PrivacyClass.Private);
        if (isPrivate)
        {
            AssertPlaceholder(signal, SignalSource.BrowserTab);
        }
    }

    [Theory]
    [InlineData("mstsc", PrivacyClass.Business)]
    [InlineData("excel", PrivacyClass.Business)]
    [InlineData("windowsterminal", PrivacyClass.Business)]
    [InlineData("notepad++", PrivacyClass.Business)]
    [InlineData("chrome", PrivacyClass.Unknown)]
    [InlineData("vlc", PrivacyClass.Unknown)]
    public void Builtin_rules_mark_work_tools_as_business(string process, PrivacyClass expected)
    {
        var policy = new PrivacyPolicy(BuiltinRules.All, false);

        Assert.Equal(expected, Normalize(Raw(SignalSource.Window, process, "Acme"), policy).Privacy);
    }

    [Fact]
    public void Normalizer_never_throws_on_odd_input()
    {
        var normalizer = new SignalNormalizer(new RuleMatcher());
        foreach (var source in Enum.GetValues<SignalSource>())
        {
            foreach (var title in new[] { "", "\0", new string('x', 100_000), "\"", " - ", "@", "\\\\", "::" })
            {
                _ = normalizer.Normalize(Raw(source, "", title, (AttrKeys.CommandLine, title), (AttrKeys.Path, title), (AttrKeys.Url, title)), PrivacyPolicy.Empty);
            }
        }
    }
}

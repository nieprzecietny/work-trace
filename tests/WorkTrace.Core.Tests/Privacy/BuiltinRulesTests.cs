using WorkTrace.Core.Model;
using WorkTrace.Core.Privacy;
using WorkTrace.Core.Rules;

namespace WorkTrace.Core.Tests.Privacy;

public sealed class BuiltinRulesTests
{
    [Fact]
    public void Every_builtin_rule_is_valid()
    {
        var matcher = new RuleMatcher();

        Assert.NotEmpty(BuiltinRules.All);
        Assert.All(BuiltinRules.All, rule => Assert.Null(matcher.Validate(rule)));
    }

    [Fact]
    public void Every_builtin_rule_is_a_seeded_gate_rule()
    {
        Assert.All(BuiltinRules.All, rule =>
        {
            Assert.Equal(0, rule.Id);
            Assert.Equal(RuleOrigin.Builtin, rule.Origin);
            Assert.Equal(900, rule.Priority);
            Assert.True(rule.Enabled);
            Assert.Null(rule.TopicId);
            Assert.Contains(rule.Action, new[] { RuleAction.MarkBusiness, RuleAction.MarkPrivate });
            Assert.False(string.IsNullOrWhiteSpace(rule.Note));
        });
    }

    [Fact]
    public void Private_rules_are_domain_or_process_rules_and_business_rules_are_process_rules()
    {
        Assert.All(BuiltinRules.All.Where(rule => rule.Action == RuleAction.MarkPrivate),
            rule => Assert.Contains(rule.Field, new[] { RuleField.Domain, RuleField.Process }));
        Assert.All(BuiltinRules.All.Where(rule => rule.Action == RuleAction.MarkPrivate && rule.Field == RuleField.Process),
            rule => Assert.Contains(rule.Pattern, BuiltinRules.PrivateProcesses));
        Assert.Empty(BuiltinRules.PrivateProcesses.Intersect(BuiltinRules.BusinessProcesses));
        Assert.All(BuiltinRules.All.Where(rule => rule.Action == RuleAction.MarkBusiness), rule => Assert.Equal(RuleField.Process, rule.Field));
        Assert.DoesNotContain(BuiltinRules.All, rule => rule.Field == RuleField.Text || rule.Field == RuleField.Any);
    }

    [Fact]
    public void Private_rules_come_first()
    {
        var firstBusiness = BuiltinRules.All.ToList().FindIndex(rule => rule.Action == RuleAction.MarkBusiness);
        var lastPrivate = BuiltinRules.All.ToList().FindLastIndex(rule => rule.Action == RuleAction.MarkPrivate);

        Assert.True(lastPrivate < firstBusiness);
    }

    [Fact]
    public void Patterns_are_lower_case_and_unique()
    {
        Assert.All(BuiltinRules.All, rule => Assert.Equal(rule.Pattern.ToLowerInvariant(), rule.Pattern));
        Assert.Equal(BuiltinRules.All.Count, BuiltinRules.All.Select(rule => (rule.Action, rule.Pattern)).Distinct().Count());
    }

    [Theory]
    [InlineData("mstsc")]
    [InlineData("putty")]
    [InlineData("kitty")]
    [InlineData("plink")]
    [InlineData("winscp")]
    [InlineData("windowsterminal")]
    [InlineData("cmd")]
    [InlineData("powershell")]
    [InlineData("pwsh")]
    [InlineData("code")]
    [InlineData("devenv")]
    [InlineData("ssms")]
    [InlineData("excel")]
    [InlineData("winword")]
    [InlineData("powerpnt")]
    [InlineData("outlook")]
    [InlineData("ms-teams")]
    [InlineData("explorer")]
    [InlineData("notepad")]
    [InlineData("notepad++")]
    [InlineData("mmc")]
    [InlineData("vmconnect")]
    public void Required_work_tools_are_business(string process)
    {
        Assert.Contains(BuiltinRules.All, rule => rule.Action == RuleAction.MarkBusiness && rule.Pattern == process);
    }

    [Theory]
    [InlineData("mbank.pl")]
    [InlineData("pkobp.pl")]
    [InlineData("ipko.pl")]
    [InlineData("santander.pl")]
    [InlineData("revolut.com")]
    [InlineData("paypal.com")]
    [InlineData("mail.google.com")]
    [InlineData("outlook.live.com")]
    [InlineData("poczta.onet.pl")]
    [InlineData("poczta.wp.pl")]
    [InlineData("facebook.com")]
    [InlineData("instagram.com")]
    [InlineData("web.whatsapp.com")]
    [InlineData("messenger.com")]
    [InlineData("pacjent.gov.pl")]
    [InlineData("luxmed.pl")]
    [InlineData("tinder.com")]
    [InlineData("sympatia.pl")]
    [InlineData("pornhub.com")]
    public void Required_personal_domains_are_private(string domain)
    {
        Assert.Contains(BuiltinRules.All, rule => rule.Action == RuleAction.MarkPrivate && rule.Pattern == domain);
    }

    [Fact]
    public void Every_builtin_rule_has_a_category_and_the_categories_keep_the_list_order()
    {
        Assert.Equal(
            new[]
            {
                "Bankowość", "Poczta prywatna", "Społeczności i komunikatory", "Zdrowie", "Randki", "Treści dla dorosłych",
                "Rozrywka", BuiltinRules.BusinessCategory,
            },
            BuiltinRules.Categories);
        Assert.All(BuiltinRules.All, rule => Assert.Contains(BuiltinRules.CategoryOf(rule), BuiltinRules.Categories));

        Rule Builtin(string pattern) => BuiltinRules.All.Single(rule => rule.Pattern == pattern);
        Assert.Equal("Bankowość", BuiltinRules.CategoryOf(Builtin("mbank.pl")));
        Assert.Equal("Rozrywka", BuiltinRules.CategoryOf(Builtin("netflix.com")));
        Assert.Equal("Rozrywka", BuiltinRules.CategoryOf(Builtin("spotify")));
        Assert.Equal(BuiltinRules.BusinessCategory, BuiltinRules.CategoryOf(Builtin("putty")));
    }

    [Fact]
    public void The_category_follows_what_the_rule_targets_not_its_note_or_action()
    {
        var seeded = BuiltinRules.All.Single(rule => rule.Pattern == "netflix.com") with { Id = 7 };

        // Edits the rules page allows without the rule leaving its category.
        Assert.Equal("Rozrywka", BuiltinRules.CategoryOf(seeded with { Note = null, Action = RuleAction.Ignore, Priority = 50, Enabled = false }));
        Assert.Equal("Rozrywka", BuiltinRules.CategoryOf(seeded with { Pattern = " Netflix.com " }));

        // A different target, or a rule the user made, is not a builtin entry.
        Assert.Null(BuiltinRules.CategoryOf(seeded with { Pattern = "netflix.example" }));
        Assert.Null(BuiltinRules.CategoryOf(seeded with { Field = RuleField.Text }));
        Assert.Null(BuiltinRules.CategoryOf(seeded with { Origin = RuleOrigin.Manual }));
    }

    [Fact]
    public void No_browser_is_marked_business()
    {
        Assert.DoesNotContain(BuiltinRules.All, rule => rule.Action == RuleAction.MarkBusiness
            && WorkTrace.Core.Signals.KnownApps.IsBrowser(rule.Pattern));
    }
}

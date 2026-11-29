using WorkTrace.App.Services;
using WorkTrace.Core.Model;
using WorkTrace.Core.Privacy;

namespace WorkTrace.App.Tests;

/// <summary>The privacy rules page shows the builtin lists as categories; only the user's own rules are listed by name.</summary>
public sealed class BuiltinRuleGroupsTests
{
    private static List<Rule> Seeded()
    {
        var id = 1;
        return [.. BuiltinRules.All.Select(rule => rule with { Id = id++ })];
    }

    private static Rule Own(string pattern, RuleAction action = RuleAction.MarkPrivate) => new()
    {
        Id = 9000 + pattern.Length,
        Action = action,
        Field = RuleField.Domain,
        Match = MatchType.Suffix,
        Pattern = pattern,
        Priority = 100,
        Origin = RuleOrigin.Manual,
        Enabled = true,
    };

    [Fact]
    public void Every_seeded_rule_is_folded_into_its_category_and_none_is_listed_by_name()
    {
        var (own, groups) = BuiltinRuleGroups.Split(Seeded());

        Assert.Empty(own);
        Assert.Equal(BuiltinRules.Categories, groups.Select(group => group.Category));
        Assert.Equal(BuiltinRules.All.Count, groups.Sum(group => group.Rules.Count));
        Assert.All(groups, group => Assert.Equal(group.Rules.Count, group.EnabledCount));

        var adult = groups.Single(group => group.Category == "Treści dla dorosłych");
        Assert.Equal(RuleAction.MarkPrivate, adult.Action);
        Assert.True(adult.Rules.Count >= 10);
        Assert.Equal(RuleAction.MarkBusiness, groups.Single(group => group.Category == BuiltinRules.BusinessCategory).Action);

        // The entertainment list holds its sites and the desktop player.
        var entertainment = groups.Single(group => group.Category == "Rozrywka");
        Assert.Equal(["netflix.com", "twitch.tv", "spotify.com", "spotify"], entertainment.Rules.Select(rule => rule.Pattern));
    }

    [Fact]
    public void The_users_own_rules_stay_listed_in_their_order()
    {
        var rules = Seeded();
        rules.Insert(0, Own("news.example"));
        rules.Add(Own("intranet.acme.example", RuleAction.MarkBusiness));

        var (own, groups) = BuiltinRuleGroups.Split(rules);

        Assert.Equal(["news.example", "intranet.acme.example"], own.Select(rule => rule.Pattern));
        Assert.Equal(BuiltinRules.All.Count, groups.Sum(group => group.Rules.Count));
    }

    [Fact]
    public void A_seeded_rule_with_a_changed_target_is_the_users_own_and_changed_actions_show_as_mixed()
    {
        var rules = Seeded();
        var retargeted = rules.FindIndex(rule => rule.Pattern == "twitch.tv");
        rules[retargeted] = rules[retargeted] with { Pattern = "clips.twitch.tv" };
        var ignored = rules.FindIndex(rule => rule.Pattern == "netflix.com");
        rules[ignored] = rules[ignored] with { Action = RuleAction.Ignore, Enabled = false };

        var (own, groups) = BuiltinRuleGroups.Split(rules);

        Assert.Equal(["clips.twitch.tv"], own.Select(rule => rule.Pattern));
        var entertainment = groups.Single(group => group.Category == "Rozrywka");
        Assert.Equal(3, entertainment.Rules.Count);
        Assert.Equal(2, entertainment.EnabledCount);
        Assert.Null(entertainment.Action);
    }

    [Fact]
    public void A_category_whose_rules_were_all_deleted_is_not_shown()
    {
        var rules = Seeded().Where(rule => BuiltinRules.CategoryOf(rule) != "Randki").ToList();

        var (_, groups) = BuiltinRuleGroups.Split(rules);

        Assert.DoesNotContain(groups, group => group.Category == "Randki");
        Assert.Equal(BuiltinRules.Categories.Count - 1, groups.Count);
    }
}

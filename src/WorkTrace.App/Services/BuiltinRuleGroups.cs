using WorkTrace.Core.Model;
using WorkTrace.Core.Privacy;

namespace WorkTrace.App.Services;

/// <summary>
/// One builtin list as the rules page shows it: a category with its seeded rules. The page shows the category and
/// the counts; the individual names appear only when the user unfolds it.
/// </summary>
public sealed record BuiltinRuleGroup(string Category, IReadOnlyList<Rule> Rules)
{
    public int EnabledCount => Rules.Count(rule => rule.Enabled);

    /// <summary>The action all rules of the category share; null when the user changed some of them.</summary>
    public RuleAction? Action => Rules.Select(rule => rule.Action).Distinct().Take(2).ToList() is [var only] ? only : null;
}

public static class BuiltinRuleGroups
{
    /// <summary>
    /// Splits privacy-gate rules into the user's own (everything that is not a builtin entry, in the given order)
    /// and the builtin lists by category, in the order of <see cref="BuiltinRules.Categories"/>.
    /// </summary>
    public static (IReadOnlyList<Rule> Own, IReadOnlyList<BuiltinRuleGroup> Groups) Split(IEnumerable<Rule> rules)
    {
        var own = new List<Rule>();
        var byCategory = new Dictionary<string, List<Rule>>();
        foreach (var rule in rules)
        {
            if (BuiltinRules.CategoryOf(rule) is not { } category)
            {
                own.Add(rule);
                continue;
            }

            if (!byCategory.TryGetValue(category, out var list))
            {
                byCategory[category] = list = [];
            }

            list.Add(rule);
        }

        var groups = BuiltinRules.Categories
            .Where(byCategory.ContainsKey)
            .Select(category => new BuiltinRuleGroup(category, byCategory[category]))
            .ToList();
        return (own, groups);
    }
}

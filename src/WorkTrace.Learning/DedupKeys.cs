using System.Globalization;
using WorkTrace.Core.Model;

namespace WorkTrace.Learning;

/// <summary>Suggestion dedup keys as defined in the design document (section 5).</summary>
public static class DedupKeys
{
    /// <summary>Placeholder for a rule without a source filter.</summary>
    public const string AnySource = "*";

    public static string Assign(long signalId, long topicId) =>
        string.Create(CultureInfo.InvariantCulture, $"assign:{signalId}:{topicId}");

    /// <summary><c>rule:{action}:{source}:{field}:{match}:{pattern}:{topicId}</c> with enum names; source "*" when null.</summary>
    public static string Rule(Rule rule) => string.Create(
        CultureInfo.InvariantCulture,
        $"rule:{rule.Action}:{(rule.Source is { } s ? s.ToString() : AnySource)}:{rule.Field}:{rule.Match}:{rule.Pattern}:{rule.TopicId}");

    public static string Group(string field, string value) => $"group:{field}:{value}";
}

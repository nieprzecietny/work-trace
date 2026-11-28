using System.Globalization;
using System.Text.RegularExpressions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Services;

/// <summary>Mutable edit model of a topic for the Tematy page.</summary>
public sealed class TopicForm
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public long? ParentId { get; set; }
    public string? Code { get; set; }
    public bool Billable { get; set; } = true;
    public int? DecayMinutes { get; set; }
    public string? Color { get; set; }
    public string? Notes { get; set; }

    public static TopicForm From(Topic topic) => new()
    {
        Id = topic.Id,
        Name = topic.Name,
        ParentId = topic.ParentId,
        Code = topic.Code,
        Billable = topic.Billable,
        DecayMinutes = topic.DecayMinutes,
        Color = topic.Color,
        Notes = topic.Notes,
    };

    /// <summary>Polish error message, or null when valid.</summary>
    public string? Validate(TopicTree tree)
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            return "Podaj nazwę tematu.";
        }

        if (DecayMinutes is { } d && d is < 1 or > 1440)
        {
            return "Zanik musi mieścić się w zakresie 1–1440 minut (puste = wartość globalna).";
        }

        if (Color is { Length: > 0 } c && !Regex.IsMatch(c, "^#[0-9a-fA-F]{6}$"))
        {
            return "Kolor musi mieć postać #rrggbb.";
        }

        if (ParentId is { } parent)
        {
            if (tree.Find(parent) is null)
            {
                return "Wybrany temat nadrzędny nie istnieje.";
            }

            if (Id != 0 && tree.SubtreeOf(Id).Contains(parent))
            {
                return "Temat nie może być przeniesiony pod siebie ani pod swój podtemat.";
            }
        }

        var name = Name.Trim();
        var siblings = tree.All.Where(t => t.ParentId == ParentId && t.Id != Id);
        if (siblings.Any(t => string.Equals(t.Name, name, StringComparison.CurrentCultureIgnoreCase)))
        {
            return "Na tym poziomie istnieje już temat o tej nazwie.";
        }

        return null;
    }

    public Topic ToTopic(Topic? existing) => (existing ?? new Topic { Name = "" }) with
    {
        Name = Name.Trim(),
        ParentId = ParentId,
        Code = Blank(Code),
        Billable = Billable,
        DecayMinutes = DecayMinutes,
        Color = Blank(Color),
        Notes = Blank(Notes),
    };

    internal static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

/// <summary>Mutable edit model of a rule for the Reguły page.</summary>
public sealed class RuleForm
{
    public long Id { get; set; }
    public RuleAction Action { get; set; } = RuleAction.AssignTopic;
    public long? TopicId { get; set; }
    public SignalSource? Source { get; set; }
    public RuleField Field { get; set; } = RuleField.Any;
    public MatchType Match { get; set; } = MatchType.Contains;
    public string Pattern { get; set; } = "";
    public int Priority { get; set; } = 100;
    public bool Enabled { get; set; } = true;
    public string? Note { get; set; }
    public RuleOrigin Origin { get; set; } = RuleOrigin.Manual;

    public static RuleForm From(Rule rule) => new()
    {
        Id = rule.Id,
        Action = rule.Action,
        TopicId = rule.TopicId,
        Source = rule.Source,
        Field = rule.Field,
        Match = rule.Match,
        Pattern = rule.Pattern,
        Priority = rule.Priority,
        Enabled = rule.Enabled,
        Note = rule.Note,
        Origin = rule.Origin,
    };

    public Rule ToRule() => new()
    {
        Id = Id,
        Action = Action,
        TopicId = Action == RuleAction.AssignTopic ? TopicId : null,
        Source = Source,
        Field = Field,
        Match = Match,
        Pattern = Pattern.Trim(),
        Priority = Priority,
        Enabled = Enabled,
        Note = TopicForm.Blank(Note),
        Origin = Origin,
    };
}

/// <summary>Parses durations typed by the user: "1:30", "90" (minutes), "1,5h", "1.5 h", "45m", "2h 15m".</summary>
public static class DurationText
{
    private static readonly Regex HoursMinutes = new(@"^\s*(\d{1,3}):([0-5]?\d)\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex Units = new(@"^\s*(?:(\d+(?:[.,]\d+)?)\s*h)?\s*(?:(\d+)\s*m(?:in)?)?\s*$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static bool TryParse(string? text, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
        {
            duration = TimeSpan.FromMinutes(minutes);
            return minutes > 0;
        }

        if (HoursMinutes.Match(text) is { Success: true } hm)
        {
            duration = new TimeSpan(int.Parse(hm.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(hm.Groups[2].Value, CultureInfo.InvariantCulture), 0);
            return duration > TimeSpan.Zero;
        }

        if (Units.Match(text) is { Success: true } u && (u.Groups[1].Success || u.Groups[2].Success))
        {
            var hours = u.Groups[1].Success
                ? double.Parse(u.Groups[1].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)
                : 0;
            var mins = u.Groups[2].Success ? int.Parse(u.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            duration = TimeSpan.FromMinutes(Math.Round(hours * 60) + mins);
            return duration > TimeSpan.Zero;
        }

        return false;
    }
}

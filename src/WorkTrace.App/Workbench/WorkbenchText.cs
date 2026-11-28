using WorkTrace.App.Services;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Workbench;

/// <summary>Polish labels used by the workbench pages.</summary>
public static class WorkbenchText
{
    public const string PrivateName = "(prywatne)";
    public const string AcceptedNote = "zaakceptowana sugestia";

    public static string State(SessionState? state) => state switch
    {
        null => "tracker nie działa",
        SessionState.Active => "aktywny",
        SessionState.Idle => "bezczynny",
        SessionState.Locked => "zablokowany",
        SessionState.Suspended => "uśpiony",
        SessionState.Paused => "wstrzymany",
        _ => state.ToString()!,
    };

    public static string Reason(GapReason reason) => reason switch
    {
        GapReason.Idle => "Bezczynność",
        GapReason.Locked => "Blokada",
        GapReason.Suspended => "Uśpienie",
        _ => reason.ToString(),
    };

    public static string Thread(TopicTree tree, AllocationBucket bucket, long? topicId) =>
        bucket == AllocationBucket.Topic ? tree.PathOf(topicId) : Fmt.Bucket(bucket);

    public static string Percent(double fraction) =>
        Math.Round(Math.Clamp(fraction, 0, 1) * 100, MidpointRounding.AwayFromZero).ToString("0", Fmt.Pl) + "%";

    /// <summary>Display name of a signal; placeholders never show anything but their fixed name.</summary>
    public static string SignalName(Signal signal) =>
        signal.Identity.IsPlaceholder || signal.Privacy == PrivacyClass.Private
            ? (signal.Identity.Key == SignalKey.ExpiredKey ? "(wygasłe)" : PrivateName)
            : signal.DisplayName;

    /// <summary>"domena", "host", "ścieżka" … for a grouper field (attribute key or "token").</summary>
    public static string GroupField(string field) => field switch
    {
        AttrKeys.Host => "host",
        AttrKeys.Domain => "domena",
        AttrKeys.Share => "udział",
        AttrKeys.Session => "sesja",
        AttrKeys.Path => "ścieżka",
        AttrKeys.User => "użytkownik",
        AttrKeys.Ip => "IP",
        AttrKeys.Adapter => "karta sieciowa",
        "token" => "słowo",
        _ => field,
    };

    /// <summary>Polish one-line description of a rule, e.g. "przypisz temat „acme / Sieć”, gdy domena równe „acme.example”".</summary>
    public static string Describe(Rule rule, TopicTree tree)
    {
        var what = rule.Action == RuleAction.AssignTopic
            ? $"przypisz temat „{tree.PathOf(rule.TopicId)}”"
            : Fmt.Action(rule.Action);
        var source = rule.Source is { } s ? $" ({Fmt.Source(s)})" : "";
        return $"{what}, gdy {Fmt.Field(rule.Field)} {Fmt.Match(rule.Match)} „{rule.Pattern}”{source}";
    }
}

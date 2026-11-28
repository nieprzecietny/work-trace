using System.Globalization;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Services;

/// <summary>Polish display formatting shared by the dashboard and the tray.</summary>
public static class Fmt
{
    public static readonly CultureInfo Pl = CultureInfo.GetCultureInfo("pl-PL");

    /// <summary>
    /// A number for a style or SVG attribute. Always invariant: under pl-PL a plain interpolation writes a decimal
    /// comma ("1,7rem"), which browsers reject, so the whole declaration is silently dropped.
    /// </summary>
    public static string Css(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>"1:05" (hours:minutes), "0:00" for zero; negative values are shown as zero.</summary>
    public static string Duration(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        var minutes = (long)Math.Round(span.TotalMinutes, MidpointRounding.AwayFromZero);
        return $"{minutes / 60}:{minutes % 60:00}";
    }

    /// <summary>Empty for zero, otherwise <see cref="Duration"/>.</summary>
    public static string DurationOrBlank(TimeSpan span) => span <= TimeSpan.FromSeconds(30) ? "" : Duration(span);

    public static string Hours(TimeSpan span) => Math.Round(span.TotalHours, 2).ToString("0.00", Pl);

    public static DateTimeOffset ToLocal(DateTimeOffset utc, TimeZoneInfo? zone = null) =>
        TimeZoneInfo.ConvertTime(utc, zone ?? TimeZoneInfo.Local);

    public static string Time(DateTimeOffset utc, TimeZoneInfo? zone = null) => ToLocal(utc, zone).ToString("HH:mm", Pl);

    public static string DateTime(DateTimeOffset utc, TimeZoneInfo? zone = null) => ToLocal(utc, zone).ToString("dd.MM.yyyy HH:mm", Pl);

    public static string Day(DateOnly day) => day.ToString("ddd dd.MM", Pl);

    /// <summary>UTC instant of local midnight at the start of <paramref name="day"/>.</summary>
    public static DateTimeOffset StartOfDayUtc(DateOnly day, TimeZoneInfo? zone = null) =>
        LocalToUtc(day.ToDateTime(TimeOnly.MinValue), zone);

    /// <summary>Interprets a wall-clock time in <paramref name="zone"/>; invalid (DST gap) times move forward.</summary>
    public static DateTimeOffset LocalToUtc(System.DateTime local, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        local = System.DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        var offset = zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    public static DateOnly LocalDay(DateTimeOffset utc, TimeZoneInfo? zone = null) => DateOnly.FromDateTime(ToLocal(utc, zone).DateTime);

    public static string Mode(AllocationMode mode) => mode switch
    {
        AllocationMode.Weighted => "Ważony (pierwszy plan + tło)",
        AllocationMode.Equal => "Równy podział",
        AllocationMode.Full => "Pełny czas każdego wątku",
        AllocationMode.ForegroundOnly => "Tylko pierwszy plan",
        _ => mode.ToString(),
    };

    public static string Bucket(AllocationBucket bucket) => bucket switch
    {
        AllocationBucket.Topic => "Temat",
        AllocationBucket.Unassigned => "Nieprzypisane",
        AllocationBucket.Private => "Prywatne",
        AllocationBucket.Ignored => "Ignorowane",
        _ => bucket.ToString(),
    };

    public static string Source(SignalSource? source) => source switch
    {
        null => "dowolne",
        SignalSource.Window => "okno",
        SignalSource.BrowserTab => "karta przeglądarki",
        SignalSource.TerminalTab => "karta terminala",
        SignalSource.Rdp => "RDP",
        SignalSource.Ssh => "SSH",
        SignalSource.Vpn => "VPN",
        SignalSource.OfficeDoc => "dokument Office",
        SignalSource.ExplorerPath => "folder Eksploratora",
        SignalSource.SmbShare => "udział SMB",
        _ => source.ToString()!,
    };

    public static string Field(RuleField field) => field switch
    {
        RuleField.Any => "dowolne",
        RuleField.Text => "tekst",
        RuleField.Process => "proces",
        RuleField.Host => "host",
        RuleField.Domain => "domena",
        RuleField.Path => "ścieżka",
        RuleField.User => "użytkownik",
        RuleField.Session => "sesja",
        RuleField.Adapter => "karta sieciowa",
        RuleField.Share => "udział",
        RuleField.Ip => "IP",
        _ => field.ToString(),
    };

    public static string Match(MatchType match) => match switch
    {
        MatchType.Equals => "równe",
        MatchType.Contains => "zawiera",
        MatchType.Prefix => "zaczyna się od",
        MatchType.Suffix => "kończy się na",
        MatchType.Glob => "wzorzec * ?",
        MatchType.Regex => "wyrażenie regularne",
        MatchType.Cidr => "podsieć CIDR",
        _ => match.ToString(),
    };

    public static string Action(RuleAction action) => action switch
    {
        RuleAction.AssignTopic => "przypisz temat",
        RuleAction.MarkPrivate => "prywatne",
        RuleAction.Ignore => "ignoruj",
        RuleAction.MarkBusiness => "służbowe",
        _ => action.ToString(),
    };

    public static string Origin(RuleOrigin origin) => origin switch
    {
        RuleOrigin.Manual => "ręczna",
        RuleOrigin.Mined => "wykryta",
        RuleOrigin.Builtin => "wbudowana",
        _ => origin.ToString(),
    };

    public static string Origin(ManualEntryOrigin origin) => origin switch
    {
        ManualEntryOrigin.Timer => "stoper",
        ManualEntryOrigin.Retro => "dopisany",
        ManualEntryOrigin.Gap => "z luki",
        _ => origin.ToString(),
    };
}

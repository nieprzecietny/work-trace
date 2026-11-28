using WorkTrace.Core.Model;

namespace WorkTrace.App.Services;

/// <summary>Edit model of a manual entry: local date, from–to or start + duration, activity, note.</summary>
public sealed class ManualEntryForm
{
    public long Id { get; set; }
    public long? TopicId { get; set; }
    public DateOnly Date { get; set; }
    public TimeOnly From { get; set; } = new(9, 0);
    public TimeOnly To { get; set; } = new(10, 0);
    public bool UseDuration { get; set; }
    public string Duration { get; set; } = "";
    public string? Activity { get; set; }
    public string? Note { get; set; }
    public bool IsRunning { get; private set; }
    public ManualEntryOrigin Origin { get; private set; } = ManualEntryOrigin.Retro;

    public static ManualEntryForm New(DateOnly date) => new() { Date = date };

    public static ManualEntryForm FromEntry(ManualEntry entry, TimeZoneInfo zone)
    {
        var start = Fmt.ToLocal(entry.StartUtc, zone);
        var form = new ManualEntryForm
        {
            Id = entry.Id,
            TopicId = entry.TopicId,
            Date = DateOnly.FromDateTime(start.DateTime),
            From = TimeOnly.FromDateTime(start.DateTime),
            Activity = entry.Activity,
            Note = entry.Note,
            IsRunning = entry.IsRunning,
            Origin = entry.Origin,
        };
        if (entry.EndUtc is { } end)
        {
            var localEnd = Fmt.ToLocal(end, zone);
            form.To = TimeOnly.FromDateTime(localEnd.DateTime);
            form.Duration = Fmt.Duration(end - entry.StartUtc);
            // An entry ending on a later day can only be expressed as a duration.
            form.UseDuration = DateOnly.FromDateTime(localEnd.DateTime) != form.Date && form.To != TimeOnly.MinValue;
        }

        return form;
    }

    /// <summary>Builds the entry, or returns a Polish error message.</summary>
    public string? TryBuild(TimeZoneInfo zone, DateTimeOffset nowUtc, out ManualEntry entry)
    {
        entry = null!;
        var start = Fmt.LocalToUtc(Date.ToDateTime(From), zone);
        DateTimeOffset? end;
        if (IsRunning)
        {
            if (start > nowUtc)
            {
                return "Początek działającego stopera nie może być w przyszłości.";
            }

            end = null;
        }
        else if (UseDuration)
        {
            if (!DurationText.TryParse(Duration, out var duration))
            {
                return "Nieprawidłowy czas trwania (np. 1:30, 90, 1,5h, 45m).";
            }

            if (duration > TimeSpan.FromHours(24))
            {
                return "Wpis nie może być dłuższy niż 24 godziny.";
            }

            end = start + duration;
        }
        else
        {
            // "Do 00:00" means midnight at the end of the day.
            var endLocal = To == TimeOnly.MinValue ? Date.AddDays(1).ToDateTime(TimeOnly.MinValue) : Date.ToDateTime(To);
            end = Fmt.LocalToUtc(endLocal, zone);
            if (end <= start)
            {
                return "Koniec musi być później niż początek.";
            }
        }

        entry = new ManualEntry
        {
            Id = Id,
            TopicId = TopicId,
            StartUtc = start,
            EndUtc = end,
            Activity = TopicForm.Blank(Activity),
            Note = TopicForm.Blank(Note),
            Origin = Origin,
        };
        return null;
    }
}

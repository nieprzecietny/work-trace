using System.Globalization;

namespace WorkTrace.App.Workbench;

/// <summary>
/// Parses the value of an <c>&lt;input type="time"&gt;</c>. Browsers send "HH:mm" or, normalized, "HH:mm:ss"
/// (Blazor does the latter), so both are accepted. Bind such inputs to a string and parse with this.
/// </summary>
public static class TimeText
{
    private static readonly string[] Formats = ["HH:mm", "HH:mm:ss", "H:mm", "H:mm:ss", "HH:mm:ss.fff"];

    public static bool TryParse(string? text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text?.Trim(), Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    /// <summary>The value for the input: "HH:mm".</summary>
    public static string Format(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);
}

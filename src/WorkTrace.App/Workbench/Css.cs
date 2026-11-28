using System.Globalization;

namespace WorkTrace.App.Workbench;

/// <summary>
/// Numbers written into markup that the browser parses (style attributes, SVG attributes, CSS custom properties).
/// The app runs under pl-PL, where an interpolated double would render with a decimal comma ("12,5%") and the
/// browser would silently drop the declaration. Text shown to the user stays Polish-formatted via <c>Fmt</c>.
/// </summary>
public static class Css
{
    /// <summary>Invariant number with up to three decimals: 12.5, 0.333, 100.</summary>
    public static string Num(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            value = 0;
        }

        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>"12.5%".</summary>
    public static string Pct(double percent) => Num(percent) + "%";
}

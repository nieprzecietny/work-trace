using System.Globalization;
using WorkTrace.App.Services;

namespace WorkTrace.App.Tests;

public class FmtCssTests
{
    [Theory]
    [InlineData(1.7, "1.7")]
    [InlineData(0.5, "0.5")]
    [InlineData(12.3456, "12.346")]
    [InlineData(3, "3")]
    public void Css_numbers_use_a_decimal_point_under_the_polish_culture(double value, string expected)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pl-PL");
        try
        {
            Assert.Equal(expected, Fmt.Css(value));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}

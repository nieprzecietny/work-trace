using WorkTrace.Capture.Windows.Browser;

namespace WorkTrace.Capture.Windows.Tests.Browser;

public class BrowserTitlesTests
{
    private static BrowserInfo Browser(string process, string windowClass = BrowserCatalog.ChromiumWindowClass) =>
        BrowserCatalog.Find(process, windowClass)!;

    [Theory]
    [InlineData("chrome", "Acme invoices - Google Chrome", "Acme invoices")]
    [InlineData("msedge", "Globex portal - Microsoft\u200B Edge", "Globex portal")]
    [InlineData("msedge", "Globex portal - Microsoft Edge", "Globex portal")]
    [InlineData("brave", "Acme - wiki - Brave", "Acme - wiki")]
    [InlineData("vivaldi", "Acme - Vivaldi", "Acme")]
    [InlineData("opera", "Acme - Opera", "Acme")]
    [InlineData("chrome", "Google Chrome", "")]
    [InlineData("chrome", "No brand here", "No brand here")]
    public void StripBrand_RemovesBrowserSuffix(string process, string title, string expected) =>
        Assert.Equal(expected, BrowserTitles.StripBrand(title, Browser(process)));

    [Theory]
    [InlineData("Acme board \u2014 Mozilla Firefox", "Acme board")]
    [InlineData("Acme board - Mozilla Firefox", "Acme board")]
    [InlineData("Mozilla Firefox", "")]
    public void StripBrand_Firefox(string title, string expected) =>
        Assert.Equal(expected, BrowserTitles.StripBrand(title, Browser("firefox", BrowserCatalog.FirefoxWindowClass)));

    [Theory]
    [InlineData("Acme invoices and 3 more pages", "Acme invoices")]
    [InlineData("Acme invoices and 1 more page", "Acme invoices")]
    [InlineData("Acme invoices i 3 inne strony", "Acme invoices")]
    [InlineData("Acme invoices i jeszcze 5 stron", "Acme invoices")]
    [InlineData("Acme invoices", "Acme invoices")]
    public void StripMorePages_RemovesEdgeTabCount(string title, string expected) =>
        Assert.Equal(expected, BrowserTitles.StripMorePages(title));

    [Theory]
    [InlineData("Acme invoices - Memory usage - 20.2 MB", "Acme invoices")]
    [InlineData("Acme invoices — Użycie pamięci — 20,2 MB", "Acme invoices")]
    [InlineData("Acme radio - Audio playing", "Acme radio")]
    [InlineData("Acme radio - Audio playing - Memory usage - 1 GB", "Acme radio")]
    [InlineData("Acme - plan", "Acme - plan")]
    [InlineData("Pinned", "Pinned")]
    public void CleanTabName_RemovesChromiumDecorations(string name, string expected) =>
        Assert.Equal(expected, BrowserTitles.CleanTabName(name));

    [Theory]
    [InlineData("Acme invoices — Profil 1", "Acme invoices")]
    [InlineData("Acme invoices - Profile 2", "Acme invoices")]
    [InlineData("Acme invoices - Personal", "Acme invoices")]
    [InlineData("Acme invoices - Praca", "Acme invoices")]
    [InlineData("Acme invoices - Globex", "Acme invoices - Globex")]
    [InlineData("Profil 1", "Profil 1")]
    public void StripDefaultProfile(string title, string expected) =>
        Assert.Equal(expected, BrowserTitles.StripDefaultProfile(title));

    [Fact]
    public void DeriveActiveTitle_PolishEdgeWithEmDashes()
    {
        var edge = Browser("msedge");
        var title = "Acme invoices — Profil 1 — Microsoft​ Edge";
        Assert.Equal("Acme invoices", BrowserTitles.DeriveActiveTitle(title, edge, null));
        Assert.Equal("Profil 1", BrowserTitles.LearnProfile(BrowserTitles.StripBrand(title, edge), "Acme invoices"));
    }

    [Fact]
    public void LearnProfile_FindsProfileSegment()
    {
        Assert.Equal("Work", BrowserTitles.LearnProfile("Acme invoices and 2 more pages - Work", "Acme invoices"));
        Assert.Equal("Praca", BrowserTitles.LearnProfile("Acme invoices - Praca", "Acme invoices"));
        Assert.Null(BrowserTitles.LearnProfile("Acme invoices", "Acme invoices"));
        Assert.Null(BrowserTitles.LearnProfile("Globex", "Acme invoices"));
    }

    [Fact]
    public void DeriveActiveTitle_StripsBrandProfileAndPageCount()
    {
        var edge = Browser("msedge");
        Assert.Equal("Acme - plan", BrowserTitles.DeriveActiveTitle("Acme - plan and 4 more pages - Work - Microsoft\u200B Edge", edge, "Work"));
        Assert.Equal("Acme - plan", BrowserTitles.DeriveActiveTitle("Acme - plan - Microsoft\u200B Edge", edge, "Work"));
    }

    [Theory]
    [InlineData("Acme invoices - Google Chrome (Incognito)")]
    [InlineData("New Tab - Incognito - Google Chrome")]
    [InlineData("Nowa karta - Google Chrome (Tryb incognito)")]
    [InlineData("New InPrivate tab - [InPrivate] - Microsoft\u200B Edge")]
    [InlineData("Nowa karta InPrivate i 2 inne strony - InPrivate - Microsoft\u200B Edge")]
    [InlineData("Acme \u2014 Mozilla Firefox Private Browsing")]
    [InlineData("Acme \u2014 Mozilla Firefox \u2014 Przeglądanie prywatne")]
    [InlineData("Acme \u2014 Mozilla Firefox (tryb prywatny)")]
    [InlineData("Acme - Brave (Private)")]
    public void IsPrivateTitle_RecognisesEnglishAndPolishMarkers(string title) =>
        Assert.True(BrowserTitles.IsPrivateTitle(title));

    [Theory]
    [InlineData("Acme invoices - Google Chrome")]
    [InlineData("Globex portal and 2 more pages - Work - Microsoft\u200B Edge")]
    [InlineData("Acme \u2014 Mozilla Firefox")]
    [InlineData("Private equity at Globex - Google Chrome")]
    public void IsPrivateTitle_NormalWindows(string title) =>
        Assert.False(BrowserTitles.IsPrivateTitle(title));

    [Theory]
    [InlineData("Incognito", true)]
    [InlineData("Incognito (2)", true)]
    [InlineData("InPrivate", true)]
    [InlineData("Przeglądanie InPrivate", true)]
    [InlineData("Tryb incognito", true)]
    [InlineData("Private browsing", true)]
    [InlineData("Przeglądanie prywatne", true)]
    [InlineData("Work", false)]
    [InlineData("", false)]
    public void IsPrivateIndicatorName(string name, bool expected) =>
        Assert.Equal(expected, BrowserTitles.IsPrivateIndicatorName(name));

    [Fact]
    public void MatchTab_PrefersExactThenLongestPrefix()
    {
        string[] tabs = ["Acme", "Acme invoices", "Globex portal - Audio playing"];
        Assert.Equal(1, BrowserTitles.MatchTab(tabs, "Acme invoices"));
        Assert.Equal(1, BrowserTitles.MatchTab(tabs, "Acme invoices - Work"));
        Assert.Equal(2, BrowserTitles.MatchTab(tabs, "Globex portal"));
        Assert.Equal(-1, BrowserTitles.MatchTab(tabs, "Initech"));
        Assert.Equal(-1, BrowserTitles.MatchTab(tabs, ""));
    }

    [Theory]
    [InlineData("https://acme.example/invoices?id=1", "https://acme.example/invoices?id=1")]
    [InlineData("acme.example/invoices", "https://acme.example/invoices")]
    [InlineData("localhost:5000/app", "https://localhost:5000/app")]
    [InlineData("intranet.globex.test:8443", "https://intranet.globex.test:8443")]
    [InlineData("about:blank", "about:blank")]
    [InlineData("edge://settings", "edge://settings")]
    [InlineData(@"C:\fixtures\acme.html", "file:///C:/fixtures/acme.html")]
    [InlineData("acme invoices", null)]
    [InlineData("acme", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void NormalizeAddress(string? input, string? expected) =>
        Assert.Equal(expected, BrowserTitles.NormalizeAddress(input));

    [Fact]
    public void Catalog_RequiresMatchingWindowClass()
    {
        Assert.NotNull(BrowserCatalog.Find("chrome", BrowserCatalog.ChromiumWindowClass));
        Assert.Null(BrowserCatalog.Find("chrome", BrowserCatalog.FirefoxWindowClass));
        Assert.Null(BrowserCatalog.Find("code", BrowserCatalog.ChromiumWindowClass));
        Assert.NotNull(BrowserCatalog.Find("firefox", BrowserCatalog.FirefoxWindowClass));
    }
}

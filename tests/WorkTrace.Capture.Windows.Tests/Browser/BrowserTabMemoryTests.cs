using WorkTrace.Capture.Windows.Browser;
using WorkTrace.Capture.Windows.Uia;
using WorkTrace.Core.Model;

namespace WorkTrace.Capture.Windows.Tests.Browser;

/// <summary>
/// The address is readable only for the active tab of the foreground window. These tests pin down that a tab keeps
/// its address after it moves to the background, and that a tab whose address was never seen is not reported.
/// Synthetic windows and pages only.
/// </summary>
public class BrowserTabMemoryTests
{
    private const string Jira = "ACME-142 Wymiana przełączników";
    private const string Portal = "Zamówienia – portal globex";
    private const string JiraUrl = "https://jira.acme.example/browse/ACME-142";
    private const string PortalUrl = "https://portal.globex.example/zamowienia";

    private static readonly BrowserInfo Chrome = BrowserCatalog.Find("chrome", BrowserCatalog.ChromiumWindowClass)!;

    private static TopLevelWindow Window(string activePage) =>
        new(0x4242, BrowserCatalog.ChromiumWindowClass, $"{activePage} - Google Chrome", 1000, "chrome");

    private static TabStripScan Scan(string selected, string? address, params string[] tabs) =>
        new([.. tabs.Select(name => new UiaTab(name, name == selected))], address, PrivateIndicator: false, SawToolBar: true);

    private static string? UrlOf(RawSignal signal) =>
        signal.Attributes.TryGetValue(AttrKeys.Url, out var url) ? url : null;

    [Fact]
    public void A_tab_whose_address_was_never_seen_is_not_reported()
    {
        var state = new BrowserCollector.WindowState();
        var window = Window(Jira);
        state.Apply(Scan(Jira, JiraUrl, Jira, Portal), window, Chrome, addressRead: true);

        var signals = BrowserCollector.BuildSignals(window, Chrome, state, isForeground: true);

        var only = Assert.Single(signals);
        Assert.Equal(Jira, only.Title);
        Assert.True(only.IsActiveInWindow);
        Assert.Contains("jira.acme.example", UrlOf(only));
    }

    [Fact]
    public void A_tab_keeps_its_address_after_it_moves_to_the_background()
    {
        var state = new BrowserCollector.WindowState();
        state.Apply(Scan(Jira, JiraUrl, Jira, Portal), Window(Jira), Chrome, addressRead: true);

        var window = Window(Portal);
        state.Apply(Scan(Portal, PortalUrl, Jira, Portal), window, Chrome, addressRead: true);
        var signals = BrowserCollector.BuildSignals(window, Chrome, state, isForeground: true);

        Assert.Equal(2, signals.Count);
        var jira = signals.Single(signal => signal.Title == Jira);
        var portal = signals.Single(signal => signal.Title == Portal);
        Assert.False(jira.IsActiveInWindow);
        Assert.Contains("jira.acme.example", UrlOf(jira));
        Assert.True(portal.IsActiveInWindow);
        Assert.Contains("portal.globex.example", UrlOf(portal));
    }

    [Fact]
    public void Addresses_survive_while_the_window_itself_is_in_the_background()
    {
        var state = new BrowserCollector.WindowState();
        state.Apply(Scan(Jira, JiraUrl, Jira, Portal), Window(Jira), Chrome, addressRead: true);
        var window = Window(Portal);
        state.Apply(Scan(Portal, PortalUrl, Jira, Portal), window, Chrome, addressRead: true);

        // A background refresh never reads the address.
        state.Apply(Scan(Portal, null, Jira, Portal), window, Chrome, addressRead: false);
        var signals = BrowserCollector.BuildSignals(window, Chrome, state, isForeground: false);

        Assert.Equal(2, signals.Count);
        Assert.All(signals, signal => Assert.NotNull(UrlOf(signal)));
    }

    [Fact]
    public void A_closed_tab_is_forgotten()
    {
        var state = new BrowserCollector.WindowState();
        state.Apply(Scan(Jira, JiraUrl, Jira, Portal), Window(Jira), Chrome, addressRead: true);
        var window = Window(Portal);
        state.Apply(Scan(Portal, PortalUrl, Portal), window, Chrome, addressRead: true);

        // A new tab with the old name appears in the background: its address is unknown again.
        state.Apply(Scan(Portal, PortalUrl, Portal, Jira), window, Chrome, addressRead: true);
        var signals = BrowserCollector.BuildSignals(window, Chrome, state, isForeground: true);

        Assert.Equal(Portal, Assert.Single(signals).Title);
    }

    [Fact]
    public void A_browser_without_a_readable_address_reports_only_its_focused_tab_by_title()
    {
        var state = new BrowserCollector.WindowState();
        var window = Window(Jira);
        state.Apply(Scan(Jira, null, Jira, Portal), window, Chrome, addressRead: true);

        var focused = Assert.Single(BrowserCollector.BuildSignals(window, Chrome, state, isForeground: true));
        Assert.Equal(Jira, focused.Title);
        Assert.Null(UrlOf(focused));

        Assert.Empty(BrowserCollector.BuildSignals(window, Chrome, state, isForeground: false));
    }

    [Fact]
    public void Once_the_address_bar_works_a_focused_tab_without_an_address_is_not_reported()
    {
        var state = new BrowserCollector.WindowState();
        state.Apply(Scan(Jira, JiraUrl, Jira), Window(Jira), Chrome, addressRead: true);

        // A new tab page has an empty address bar.
        var window = Window(Portal);
        state.Apply(Scan(Portal, null, Jira, Portal), window, Chrome, addressRead: true);
        var signals = BrowserCollector.BuildSignals(window, Chrome, state, isForeground: true);

        Assert.Equal(Jira, Assert.Single(signals).Title);
    }

    [Fact]
    public void Forget_drops_every_remembered_address()
    {
        var state = new BrowserCollector.WindowState();
        state.Apply(Scan(Jira, JiraUrl, Jira), Window(Jira), Chrome, addressRead: true);

        state.Forget();

        Assert.Null(state.UrlOf(Jira));
    }
}

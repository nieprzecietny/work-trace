using WorkTrace.Core.Model;
using WorkTrace.Core.Signals;
using static WorkTrace.Core.Tests.Signals.NormalizerKit;

namespace WorkTrace.Core.Tests.Signals;

public sealed class WindowTests
{
    [Theory]
    [InlineData("notepad", "*acme-notes.txt - Notepad", "acme-notes.txt - Notepad")]
    [InlineData("notepad", "*Bez tytułu — Notatnik", "Bez tytułu — Notatnik")]
    [InlineData("notepad++", "*C:\\Clients\\Acme\\todo.txt - Notepad++", "C:\\Clients\\Acme\\todo.txt - Notepad++")]
    [InlineData("code", "● Program.cs - acme-billing - Visual Studio Code", "Program.cs - acme-billing - Visual Studio Code")]
    [InlineData("devenv", "Globex.Portal* - Microsoft Visual Studio", "Globex.Portal - Microsoft Visual Studio")]
    [InlineData("outlook", "(3) Inbox - jan@acme.example - Outlook", "Inbox - jan@acme.example - Outlook")]
    [InlineData("thunderbird", "Inbox (12) - Mozilla Thunderbird", "Inbox - Mozilla Thunderbird")]
    [InlineData("outlook", "Odebrane (7) - jan@globex.example - Outlook", "Odebrane - jan@globex.example - Outlook")]
    [InlineData("slack", "[5] general - Acme", "general - Acme")]
    [InlineData("excel", "Budżet  2024\t-   Excel", "Budżet 2024 - Excel")]
    [InlineData("devenv", "Globex.Portal - Microsoft Visual Studio (Not Responding)", "Globex.Portal - Microsoft Visual Studio")]
    [InlineData("winword", "Umowa Initech - Word (Nie odpowiada)", "Umowa Initech - Word")]
    [InlineData("app", "Acme\u200B Plan\u202E", "Acme Plan")]
    [InlineData("ssms", "  Query1.sql - srv-acme-db01.master  ", "Query1.sql - srv-acme-db01.master")]
    public void Title_is_normalized(string process, string title, string expected)
    {
        var signal = Normalize(Raw(SignalSource.Window, process, title));

        Assert.Equal(expected, signal.DisplayName);
        Assert.Equal(expected.ToLowerInvariant(), signal.Identity.Key);
        Assert.Equal(process, signal.Identity.Process);
        Assert.Equal(process, signal.Attr(AttrKeys.App));
        Assert.Equal(PrivacyClass.Unknown, signal.Privacy);
    }

    [Fact]
    public void Long_title_is_capped()
    {
        var signal = Normalize(Raw(SignalSource.Window, "notepad", new string('a', 500)));

        Assert.Equal(200, signal.DisplayName.Length);
        Assert.EndsWith("…", signal.DisplayName);
        Assert.True(signal.Identity.Key.Length <= 512);
    }

    [Fact]
    public void Process_name_is_normalized()
    {
        var signal = Normalize(Raw(SignalSource.Window, @"C:\Tools\Notepad.EXE", "acme.txt - Notepad"));

        Assert.Equal("notepad", signal.Identity.Process);
    }

    [Theory]
    [InlineData("notepad", "")]
    [InlineData("notepad", "   \t ")]
    [InlineData("notepad", "(3) ")]
    [InlineData("shellexperiencehost", "Centrum akcji")]
    [InlineData("startmenuexperiencehost", "Start")]
    [InlineData("searchhost", "Search")]
    [InlineData("lockapp", "Windows Default Lock Screen")]
    [InlineData("textinputhost", "Microsoft Text Input Application")]
    [InlineData("explorer", "Program Manager")]
    [InlineData("explorer", "Przełączanie zadań")]
    [InlineData("explorer", "Task Switching")]
    [InlineData("explorer", "Widok zadań")]
    public void Shell_and_empty_windows_are_dropped(string process, string title)
    {
        Assert.Null(TryNormalize(Raw(SignalSource.Window, process, title)));
    }

    [Theory]
    [InlineData("Shell_TrayWnd")]
    [InlineData("Progman")]
    [InlineData("WorkerW")]
    [InlineData("XamlExplorerHostIslandWindow")]
    public void Shell_window_classes_are_dropped(string windowClass)
    {
        Assert.Null(TryNormalize(Raw(SignalSource.Window, "explorer", "anything", (AttrKeys.WindowClass, windowClass))));
    }

    [Fact]
    public void Explorer_folder_window_is_kept()
    {
        var signal = Normalize(Raw(SignalSource.Window, "explorer", "Projekty Acme", (AttrKeys.WindowClass, "CabinetWClass")));

        Assert.Equal("Projekty Acme", signal.DisplayName);
        Assert.Null(signal.Attr(AttrKeys.WindowClass));
    }

    [Theory]
    [InlineData("chrome", "Google Chrome")]
    [InlineData("msedge", "Microsoft Edge")]
    [InlineData("firefox", "Mozilla Firefox")]
    [InlineData("brave", "Brave")]
    [InlineData("opera", "Opera")]
    [InlineData("vivaldi", "Vivaldi")]
    public void Browser_window_never_carries_the_page_title(string process, string browserName)
    {
        var raw = Raw(
            SignalSource.Window,
            process,
            $"Wyniki badań pacjenta Nowak - {browserName}",
            (AttrKeys.Url, "https://lab.example/results/12345?patient=nowak"),
            (AttrKeys.Domain, "lab.example"),
            (AttrKeys.Path, @"C:\Users\dev\Downloads"));

        var signal = Normalize(raw);

        Assert.Equal(SignalNormalizer.BrowserWindowKey, signal.Identity.Key);
        Assert.Equal(browserName, signal.DisplayName);
        var only = Assert.Single(signal.Attributes);
        Assert.Equal(AttrKeys.App, only.Key);
        Assert.Equal(process, only.Value);
        AssertNoTrace(signal, "Nowak");
        AssertNoTrace(signal, "lab.example");
        AssertNoTrace(signal, "badań");
    }

    [Fact]
    public void Browser_window_with_empty_title_is_still_the_generic_signal()
    {
        var signal = Normalize(Raw(SignalSource.Window, "chrome", ""));

        Assert.Equal(SignalNormalizer.BrowserWindowKey, signal.Identity.Key);
    }

    [Fact]
    public void Window_keeps_handle_and_active_flag()
    {
        var raw = Raw(SignalSource.Window, "notepad", "acme.txt - Notepad") with { IsActiveInWindow = false };

        var signal = Normalize(raw);

        Assert.Equal(Handle, signal.WindowHandle);
        Assert.False(signal.IsActiveInWindow);
    }
}

public sealed class BrowserTabTests
{
    [Theory]
    [InlineData("chrome", "ACME-123 Fix login - Jira - Google Chrome", "https://jira.acme.example/browse/ACME-123?filter=4711", "jira.acme.example", "ACME-123 Fix login - Jira")]
    [InlineData("msedge", "Dashboard - Profile 1 - Microsoft\u200B Edge", "https://www.globex.example/app/dashboard", "globex.example", "Dashboard")]
    [InlineData("msedge", "Raport kwartalny i 3 inne strony - Osobisty - Microsoft Edge", "https://bi.initech.example/r/q3", "bi.initech.example", "Raport kwartalny")]
    [InlineData("msedge", "Release notes and 2 more pages - Work - Microsoft Edge", "https://docs.acme.example/rn", "docs.acme.example", "Release notes")]
    [InlineData("firefox", "Wiki — Mozilla Firefox", "http://wiki.initech.example:8080/x/y", "wiki.initech.example", "Wiki")]
    [InlineData("firefox", "Wiki - Mozilla Firefox", "HTTPS://WIKI.Initech.Example/", "wiki.initech.example", "Wiki")]
    [InlineData("chrome", "(2) Messages - Acme Chat - Google Chrome", "https://chat.acme.example/c/1", "chat.acme.example", "Messages - Acme Chat")]
    [InlineData("brave", "Pull request #12 · acme/billing - Brave", "https://code.acme.example/acme/billing/pull/12", "code.acme.example", "Pull request #12 · acme/billing")]
    [InlineData("chrome", "Grafana", "https://10.20.0.5:3000/d/abc", "10.20.0.5", "Grafana")]
    public void Tab_title_domain_and_address(string process, string title, string url, string domain, string display)
    {
        var signal = Normalize(Raw(SignalSource.BrowserTab, process, title, (AttrKeys.Url, url)));

        // The address is the URL without scheme, "www.", port and query; a start page has none.
        var path = new Uri(url).AbsolutePath.Trim('/');
        var address = path.Length == 0 ? null : $"{domain}/{path}/";
        Assert.Equal(display, signal.DisplayName);
        Assert.Equal(domain, signal.Attr(AttrKeys.Domain));
        Assert.Equal(address, signal.Attr(AttrKeys.Path));
        Assert.Equal(process, signal.Attr(AttrKeys.App));
        Assert.Equal($"{address ?? domain} | {display}".ToLowerInvariant(), signal.Identity.Key);
        Assert.Equal(PrivacyClass.Unknown, signal.Privacy);
        Assert.DoesNotContain(signal.Attributes.Values, value => value.Contains('?') || value.Contains(':'));
    }

    [Fact]
    public void Pages_with_one_title_in_two_places_are_two_signals()
    {
        var billing = Normalize(Raw(SignalSource.BrowserTab, "chrome", "All workflows - Google Chrome", (AttrKeys.Url, "https://code.acme.example/acme/billing/actions")));
        var portal = Normalize(Raw(SignalSource.BrowserTab, "chrome", "All workflows - Google Chrome", (AttrKeys.Url, "https://code.acme.example/acme/portal/actions")));
        var again = Normalize(Raw(SignalSource.BrowserTab, "chrome", "All workflows - Google Chrome", (AttrKeys.Url, "https://code.acme.example/acme/billing/actions?query=branch%3Amain#top")));

        Assert.Equal("All workflows", billing.DisplayName);
        Assert.Equal("All workflows", portal.DisplayName);
        Assert.NotEqual(billing.Identity, portal.Identity);
        Assert.Equal(billing.Identity, again.Identity);
        Assert.Equal("code.acme.example/acme/billing/actions/", billing.Attr(AttrKeys.Path));
        Assert.Equal("code.acme.example/acme/portal/actions/", portal.Attr(AttrKeys.Path));
    }

    [Theory]
    // Names stay: words, issue keys, versions, short numbers, file names, decoded spaces and letters.
    [InlineData("https://code.acme.example/acme/billing/blob/main/src/Acme.Billing/Invoice.cs", "code.acme.example/acme/billing/blob/main/src/Acme.Billing/Invoice.cs/")]
    [InlineData("https://jira.acme.example/browse/ACME-123", "jira.acme.example/browse/ACME-123/")]
    [InlineData("https://docs.acme.example/v2.3/release-2026.11/42", "docs.acme.example/v2.3/release-2026.11/42/")]
    [InlineData("https://share.acme.example/sites/Team/Shared%20Documents/Forms/AllItems.aspx", "share.acme.example/sites/Team/Shared Documents/Forms/AllItems.aspx/")]
    [InlineData("https://wiki.acme.example/wiki/Krak%C3%B3w", "wiki.acme.example/wiki/Kraków/")]
    [InlineData("https://social.acme.example/@jan/posts", "social.acme.example/@jan/posts/")]
    [InlineData("acme.example/a//b/", "acme.example/a/b/")]
    // Values become the placeholder and the rest of the path stays.
    [InlineData("https://docs.acme.example/document/d/1BxiMVs0XRA5nFMdKvBdBZjgmUUqptlbs74OgvE2upms/edit", "docs.acme.example/document/d/{id}/edit/")]
    [InlineData("https://api.acme.example/orders/123e4567-e89b-12d3-a456-426614174000/lines", "api.acme.example/orders/{id}/lines/")]
    [InlineData("https://api.acme.example/orders/AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE", "api.acme.example/orders/{id}/")]
    [InlineData("https://code.acme.example/acme/billing/commit/3f2a1bc94de07a65b8c1f0e2d3a4b5c6d7e8f901", "code.acme.example/acme/billing/commit/{id}/")]
    [InlineData("https://code.acme.example/acme/billing/actions/runs/12345678901/job/98765432109", "code.acme.example/acme/billing/actions/runs/{id}/job/{id}/")]
    [InlineData("https://files.acme.example/s/aB3dE5gH7jK9mN1pQ3rS", "files.acme.example/s/{id}/")]
    [InlineData("https://files.acme.example/s/0ab1cd2ef3gh4ij5", "files.acme.example/s/{id}/")]
    [InlineData("https://files.acme.example/t/SGVsbG8gV29ybGQ%3D", "files.acme.example/t/{id}/")]
    [InlineData("https://notes.acme.example/Plan-kwartalny-1a2b3c4d5e6f7a8b9c0d1e2f3a4b5c6d", "notes.acme.example/{id}/")]
    [InlineData("https://maps.acme.example/maps/place/Rynek+G%C5%82%C3%B3wny/@50.0619474,19.9368564,17z/data=!3m1!4b1", "maps.acme.example/maps/place/Rynek+Główny/{id}/{id}/")]
    [InlineData("https://app.acme.example/reset/***", "app.acme.example/reset/{id}/")]
    [InlineData("https://app.acme.example/a;b=c/d", "app.acme.example/{id}/d/")]
    // Nothing to keep.
    [InlineData("https://acme.example", null)]
    [InlineData("https://acme.example/?q=1#frag", null)]
    [InlineData("about:blank", null)]
    [InlineData("file:///C:/Users/dev/report.html", null)]
    public void Address_keeps_names_and_replaces_values(string url, string? expected)
    {
        Assert.Equal(expected, SignalText.WebAddressOf(url));
    }

    [Theory]
    [InlineData("billing", true)]
    [InlineData("ACME-123", true)]
    [InlineData("srv-app01", true)]
    [InlineData("user2024", true)]
    [InlineData("iPhone15Pro", true)]
    [InlineData("getUserByIdAndName", true)]
    [InlineData("how-to-configure-a-reverse-proxy-for-acme", true)]
    [InlineData("20261130", true)]
    [InlineData("T01ABCDEF", true)]
    [InlineData("123456789", false)]
    [InlineData("3f2a1bc94de0", false)]
    [InlineData("aB3dE5gH7jK9mN1p", false)]
    [InlineData("a1b2c3defghijklm", false)]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdef", false)]
    [InlineData("a,b", false)]
    [InlineData("a=b", false)]
    [InlineData("---", false)]
    [InlineData(" a", false)]
    [InlineData("", false)]
    public void Path_segment_is_a_name_or_a_value(string segment, bool name)
    {
        Assert.Equal(name, SignalText.IsPathName(segment));
    }

    [Fact]
    public void A_long_address_ends_at_a_whole_segment()
    {
        var url = "https://acme.example/" + string.Join('/', Enumerable.Range(0, 60).Select(i => $"folder-{i:00}"));

        var address = SignalText.WebAddressOf(url)!;

        Assert.True(address.Length <= SignalText.MaxWebAddressLength);
        Assert.EndsWith("/", address);
        Assert.StartsWith("acme.example/folder-00/folder-01/", address);
        var signal = Normalize(Raw(SignalSource.BrowserTab, "chrome", new string('t', 300), (AttrKeys.Url, url)));
        Assert.EndsWith(signal.DisplayName.ToLowerInvariant(), signal.Identity.Key);
    }

    [Theory]
    [InlineData("https://user:pw@WWW.Acme.Example:443/a/b?c=d#e", "acme.example")]
    [InlineData("acme.example/path?q=1", "acme.example")]
    [InlineData("www.globex.example", "globex.example")]
    [InlineData("localhost:3000/x", "localhost")]
    [InlineData("http://10.20.0.5/admin", "10.20.0.5")]
    [InlineData("https://zürich.example/", "xn--zrich-kva.example")]
    [InlineData("https://portal.acme.example.", "portal.acme.example")]
    [InlineData("about:blank", null)]
    [InlineData("chrome://settings/passwords", null)]
    [InlineData("edge://newtab", null)]
    [InlineData("file:///C:/Users/dev/report.html", null)]
    [InlineData("mailto:jan@acme.example", null)]
    [InlineData("javascript:void(0)", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("not a url at all", null)]
    public void Url_is_reduced_to_domain(string url, string? expected)
    {
        Assert.Equal(expected, SignalText.DomainOf(url));
    }

    [Fact]
    public void Url_query_fragment_credentials_and_port_never_survive()
    {
        var signal = Normalize(Raw(
            SignalSource.BrowserTab,
            "chrome",
            "Faktura - Google Chrome",
            (AttrKeys.Url, "https://jan:hunter2@billing.acme.example:8443/invoices/2026?token=abc123&user=nowak#pozycja-7"),
            (AttrKeys.Path, "/collector/said/this")));

        Assert.Equal("billing.acme.example/invoices/2026/", signal.Attr(AttrKeys.Path));
        AssertNoTrace(signal, "abc123");
        AssertNoTrace(signal, "nowak");
        AssertNoTrace(signal, "hunter2");
        AssertNoTrace(signal, "pozycja");
        AssertNoTrace(signal, "8443");
        AssertNoTrace(signal, "collector");
        Assert.Equal(new[] { AttrKeys.App, AttrKeys.Domain, AttrKeys.Path }.Order(), signal.Attributes.Keys.Order());
    }

    [Fact]
    public void A_value_in_the_path_never_survives()
    {
        var signal = Normalize(Raw(
            SignalSource.BrowserTab,
            "chrome",
            "Faktura - Google Chrome",
            (AttrKeys.Url, "https://billing.acme.example/invoices/9f8e7d6c5b4a39281706f5e4d3c2b1a0/pdf")));

        Assert.Equal("billing.acme.example/invoices/{id}/pdf/", signal.Attr(AttrKeys.Path));
        Assert.Equal("billing.acme.example/invoices/{id}/pdf/ | faktura", signal.Identity.Key);
        AssertNoTrace(signal, "9f8e7d6c");
    }

    [Theory]
    [InlineData("billing.acme.example/invoices/2026?token=abc123 - Google Chrome")]
    [InlineData("https://billing.acme.example/invoices/2026?token=abc123")]
    public void Url_shaped_title_is_replaced_by_the_domain_and_the_address_keys_the_tab(string title)
    {
        var signal = Normalize(Raw(SignalSource.BrowserTab, "chrome", title, (AttrKeys.Url, "https://billing.acme.example/invoices/2026?token=abc123")));

        Assert.Equal("billing.acme.example", signal.DisplayName);
        Assert.Equal("billing.acme.example/invoices/2026/", signal.Identity.Key);
        Assert.Equal("billing.acme.example/invoices/2026/", signal.Attr(AttrKeys.Path));
        AssertNoTrace(signal, "abc123");
    }

    [Fact]
    public void Url_shaped_title_of_a_start_page_is_replaced_by_the_domain()
    {
        var signal = Normalize(Raw(SignalSource.BrowserTab, "chrome", "https://billing.acme.example/?token=abc123", (AttrKeys.Url, "https://billing.acme.example/?token=abc123")));

        Assert.Equal("billing.acme.example", signal.DisplayName);
        Assert.Equal("billing.acme.example", signal.Identity.Key);
        AssertNoTrace(signal, "abc123");
    }

    [Fact]
    public void Url_shaped_title_without_url_is_dropped()
    {
        Assert.Null(TryNormalize(Raw(SignalSource.BrowserTab, "chrome", "billing.acme.example/invoices/secret-777 - Google Chrome")));
    }

    [Fact]
    public void Tab_without_url_keys_on_title()
    {
        var signal = Normalize(Raw(SignalSource.BrowserTab, "firefox", "Acme Wiki — Mozilla Firefox"));

        Assert.Equal("acme wiki", signal.Identity.Key);
        Assert.Null(signal.Attr(AttrKeys.Domain));
    }

    [Fact]
    public void Collector_domain_is_normalized()
    {
        var signal = Normalize(Raw(SignalSource.BrowserTab, "chrome", "Board - Google Chrome", (AttrKeys.Domain, "WWW.Globex.Example")));

        Assert.Equal("globex.example", signal.Attr(AttrKeys.Domain));
    }

    [Theory]
    [InlineData("New Tab - Google Chrome")]
    [InlineData("Nowa karta - Google Chrome")]
    [InlineData("Nowa karta - Profil 1 - Microsoft Edge")]
    [InlineData(" - Google Chrome")]
    [InlineData("")]
    public void Empty_tabs_are_dropped(string title)
    {
        Assert.Null(TryNormalize(Raw(SignalSource.BrowserTab, "chrome", title, (AttrKeys.Url, "chrome://newtab/"))));
    }
}

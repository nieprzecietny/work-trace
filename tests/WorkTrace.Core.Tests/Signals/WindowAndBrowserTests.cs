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
            $"Wyniki badań pacjenta Kowalski - {browserName}",
            (AttrKeys.Url, "https://lab.example/results/12345?patient=kowalski"),
            (AttrKeys.Domain, "lab.example"),
            (AttrKeys.Path, @"C:\Users\dev\Downloads"));

        var signal = Normalize(raw);

        Assert.Equal(SignalNormalizer.BrowserWindowKey, signal.Identity.Key);
        Assert.Equal(browserName, signal.DisplayName);
        var only = Assert.Single(signal.Attributes);
        Assert.Equal(AttrKeys.App, only.Key);
        Assert.Equal(process, only.Value);
        AssertNoTrace(signal, "Kowalski");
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
    public void Tab_title_and_domain(string process, string title, string url, string domain, string display)
    {
        var signal = Normalize(Raw(SignalSource.BrowserTab, process, title, (AttrKeys.Url, url)));

        Assert.Equal(display, signal.DisplayName);
        Assert.Equal(domain, signal.Attr(AttrKeys.Domain));
        Assert.Equal(process, signal.Attr(AttrKeys.App));
        Assert.Equal($"{domain} | {display}".ToLowerInvariant(), signal.Identity.Key);
        Assert.Equal(PrivacyClass.Unknown, signal.Privacy);
        Assert.DoesNotContain(signal.Attributes.Values, value => value.Contains('/') || value.Contains('?'));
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
    public void Url_path_and_query_never_survive()
    {
        var signal = Normalize(Raw(
            SignalSource.BrowserTab,
            "chrome",
            "Faktura - Google Chrome",
            (AttrKeys.Url, "https://billing.acme.example/invoices/secret-777?token=abc123&user=jan"),
            (AttrKeys.Path, "/invoices/secret-777")));

        AssertNoTrace(signal, "secret-777");
        AssertNoTrace(signal, "abc123");
        AssertNoTrace(signal, "invoices");
        Assert.Equal(new[] { AttrKeys.App, AttrKeys.Domain }.Order(), signal.Attributes.Keys.Order());
    }

    [Theory]
    [InlineData("billing.acme.example/invoices/secret-777?token=abc123 - Google Chrome")]
    [InlineData("https://billing.acme.example/invoices/secret-777?token=abc123")]
    public void Url_shaped_title_is_replaced_by_the_domain(string title)
    {
        var signal = Normalize(Raw(SignalSource.BrowserTab, "chrome", title, (AttrKeys.Url, "https://billing.acme.example/invoices/secret-777?token=abc123")));

        Assert.Equal("billing.acme.example", signal.DisplayName);
        Assert.Equal("billing.acme.example", signal.Identity.Key);
        AssertNoTrace(signal, "secret-777");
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

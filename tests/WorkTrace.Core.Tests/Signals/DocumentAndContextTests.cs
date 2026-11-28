using WorkTrace.Core.Model;
using WorkTrace.Core.Signals;
using static WorkTrace.Core.Tests.Signals.NormalizerKit;

namespace WorkTrace.Core.Tests.Signals;

public sealed class OfficeDocTests
{
    [Fact]
    public void Local_path_from_collector()
    {
        var signal = Normalize(Raw(SignalSource.OfficeDoc, "excel", "Budget 2024.xlsx - Excel", (AttrKeys.Path, @"C:\Clients\Acme\Budget 2024.xlsx")));

        Assert.Equal(@"c:\clients\acme\budget 2024.xlsx", signal.Identity.Key);
        Assert.Equal("Budget 2024.xlsx", signal.DisplayName);
        Assert.Equal(@"C:\Clients\Acme\Budget 2024.xlsx", signal.Attr(AttrKeys.Path));
        Assert.Equal("Budget 2024.xlsx", signal.Attr(AttrKeys.File));
        Assert.Equal("xlsx", signal.Attr(AttrKeys.Ext));
        Assert.Equal("excel", signal.Attr(AttrKeys.App));
        Assert.Null(signal.Attr(AttrKeys.Share));
        Assert.Equal(PrivacyClass.Business, signal.Privacy);
    }

    [Fact]
    public void Unc_path_sets_share_and_host()
    {
        var signal = Normalize(Raw(SignalSource.OfficeDoc, "winword", "Oferta.docx - Word", (AttrKeys.Path, @"\\fs01\projects\Globex\Oferta.DOCX")));

        Assert.Equal(@"\\fs01\projects", signal.Attr(AttrKeys.Share));
        Assert.Equal("fs01", signal.Attr(AttrKeys.Host));
        Assert.Equal("docx", signal.Attr(AttrKeys.Ext));
        Assert.Equal(@"\\fs01\projects\globex\oferta.docx", signal.Identity.Key);
    }

    [Fact]
    public void Cloud_document_drops_the_query()
    {
        var signal = Normalize(Raw(SignalSource.OfficeDoc, "excel", "Plan.xlsx - Excel",
            (AttrKeys.Path, "https://acme.sharepoint.example/sites/Finance/Shared%20Documents/Plan.xlsx?web=1&token=abc123")));

        Assert.Equal("https://acme.sharepoint.example/sites/Finance/Shared Documents/Plan.xlsx", signal.Attr(AttrKeys.Path));
        Assert.Equal("acme.sharepoint.example", signal.Attr(AttrKeys.Domain));
        Assert.Equal("Plan.xlsx", signal.Attr(AttrKeys.File));
        AssertNoTrace(signal, "abc123");
        AssertNoTrace(signal, "web=1");
    }

    [Theory]
    [InlineData("Oferta Globex.docx [Tryb zgodności] - Word", "Oferta Globex.docx", "docx")]
    [InlineData("Oferta Globex.docx [Compatibility Mode] - Word", "Oferta Globex.docx", "docx")]
    [InlineData("Umowa.docx [Tylko do odczytu] - Word", "Umowa.docx", "docx")]
    [InlineData("Zeszyt1 - Excel", "Zeszyt1", null)]
    [InlineData("Book1 - Excel", "Book1", null)]
    [InlineData("Prezentacja.pptx - Zapisano - PowerPoint", "Prezentacja.pptx", "pptx")]
    [InlineData("Budget.xlsx • Saved to this PC - Excel", "Budget.xlsx", "xlsx")]
    [InlineData("Plan.vsdx - Visio Professional", "Plan.vsdx", "vsdx")]
    [InlineData("Harmonogram.mpp - Microsoft Project", "Harmonogram.mpp", "mpp")]
    public void File_from_title_without_path(string title, string file, string? ext)
    {
        var signal = Normalize(Raw(SignalSource.OfficeDoc, "winword", title));

        Assert.Equal(file, signal.Attr(AttrKeys.File));
        Assert.Equal(ext, signal.Attr(AttrKeys.Ext));
        Assert.Equal($"file:{file}".ToLowerInvariant(), signal.Identity.Key);
        Assert.Null(signal.Attr(AttrKeys.Path));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" - Excel")]
    public void Document_without_name_is_dropped(string title)
    {
        Assert.Null(TryNormalize(Raw(SignalSource.OfficeDoc, "excel", title)));
    }
}

public sealed class ExplorerPathTests
{
    [Theory]
    [InlineData(@"C:\Clients\Acme\", @"C:\Clients\Acme")]
    [InlineData(@"c:", @"C:\")]
    [InlineData(@"D:\", @"D:\")]
    [InlineData(@"C:/Projects//Globex/", @"C:\Projects\Globex")]
    [InlineData(@"\\?\C:\Data\Initech", @"C:\Data\Initech")]
    [InlineData("file:///D:/Data/Initech", @"D:\Data\Initech")]
    [InlineData(@"\\fs01\projects\Acme\", @"\\fs01\projects\Acme")]
    [InlineData(@"\\?\UNC\fs01\projects", @"\\fs01\projects")]
    public void Path_is_normalized(string path, string expected)
    {
        var signal = Normalize(Raw(SignalSource.ExplorerPath, "explorer", "ignored", (AttrKeys.Path, path)));

        Assert.Equal(expected, signal.Attr(AttrKeys.Path));
        Assert.Equal(expected, signal.DisplayName);
        Assert.Equal(expected.ToLowerInvariant(), signal.Identity.Key);
        Assert.Equal(PrivacyClass.Business, signal.Privacy);
    }

    [Fact]
    public void Unc_path_sets_share_and_host()
    {
        var signal = Normalize(Raw(SignalSource.ExplorerPath, "explorer", "", (AttrKeys.Path, @"\\nas01.acme.example\backup\2024")));

        Assert.Equal(@"\\nas01.acme.example\backup", signal.Attr(AttrKeys.Share));
        Assert.Equal("nas01.acme.example", signal.Attr(AttrKeys.Host));
    }

    [Fact]
    public void Server_only_unc_sets_host_without_share()
    {
        var signal = Normalize(Raw(SignalSource.ExplorerPath, "explorer", "", (AttrKeys.Path, @"\\10.20.0.30")));

        Assert.Equal("10.20.0.30", signal.Attr(AttrKeys.Host));
        Assert.Equal("10.20.0.30", signal.Attr(AttrKeys.Ip));
        Assert.Null(signal.Attr(AttrKeys.Share));
    }

    [Theory]
    [InlineData(@"C:\Projects\Globex - File Explorer", @"C:\Projects\Globex")]
    [InlineData(@"C:\Projekty\Acme — Eksplorator plików", @"C:\Projekty\Acme")]
    [InlineData(@"C:\Projekty\Acme i 2 inne karty - Eksplorator plików", @"C:\Projekty\Acme")]
    public void Path_from_title(string title, string expected)
    {
        Assert.Equal(expected, Normalize(Raw(SignalSource.ExplorerPath, "explorer", title)).Attr(AttrKeys.Path));
    }

    [Theory]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")]
    [InlineData("shell:RecycleBinFolder")]
    [InlineData("search-ms:displayname=Wyniki&crumb=location:C%3A%5C")]
    [InlineData("This PC")]
    [InlineData("Ten komputer")]
    [InlineData("Szybki dostęp")]
    [InlineData("Quick access")]
    [InlineData("Kosz")]
    [InlineData("Panel sterowania\\Wszystkie elementy Panelu sterowania")]
    [InlineData("Home")]
    [InlineData("Narzędzia główne")]
    [InlineData("Downloads")]
    [InlineData("")]
    public void Shell_locations_are_dropped(string location)
    {
        Assert.Null(TryNormalize(Raw(SignalSource.ExplorerPath, "explorer", location, (AttrKeys.Path, location))));
        Assert.Null(TryNormalize(Raw(SignalSource.ExplorerPath, "explorer", location)));
    }
}

public sealed class ContextSourceTests
{
    [Fact]
    public void Vpn_adapter_from_collector()
    {
        var signal = Normalize(Raw(SignalSource.Vpn, "", "ignored", (AttrKeys.Adapter, "Acme  VPN"), (AttrKeys.Host, "vpn.acme.example")) with { WindowHandle = 0 });

        Assert.Equal("acme vpn", signal.Identity.Key);
        Assert.Equal("Acme VPN", signal.Attr(AttrKeys.Adapter));
        Assert.Equal("vpn.acme.example", signal.Attr(AttrKeys.Host));
        Assert.Equal(PrivacyClass.Business, signal.Privacy);
    }

    [Fact]
    public void Vpn_adapter_from_title()
    {
        Assert.Equal("Globex-SSL", Normalize(Raw(SignalSource.Vpn, "", "Globex-SSL")).Attr(AttrKeys.Adapter));
    }

    [Fact]
    public void Vpn_without_adapter_is_dropped()
    {
        Assert.Null(TryNormalize(Raw(SignalSource.Vpn, "", "")));
    }

    [Fact]
    public void Smb_share_and_host()
    {
        var signal = Normalize(Raw(SignalSource.SmbShare, "", "", (AttrKeys.Share, @"\\FS01.acme.example\Projects\Sub"), (AttrKeys.Path, "Z:")));

        Assert.Equal(@"\\FS01.acme.example\Projects", signal.Attr(AttrKeys.Share));
        Assert.Equal("FS01.acme.example", signal.Attr(AttrKeys.Host));
        Assert.Equal(@"Z:\", signal.Attr(AttrKeys.Path));
        Assert.Equal(@"\\fs01.acme.example\projects", signal.Identity.Key);
    }

    [Fact]
    public void Smb_share_from_title()
    {
        var signal = Normalize(Raw(SignalSource.SmbShare, "", @"\\10.20.0.30\backup"));

        Assert.Equal(@"\\10.20.0.30\backup", signal.Attr(AttrKeys.Share));
        Assert.Equal("10.20.0.30", signal.Attr(AttrKeys.Ip));
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"\\fs01")]
    [InlineData(@"C:\local")]
    public void Smb_without_share_is_dropped(string share)
    {
        Assert.Null(TryNormalize(Raw(SignalSource.SmbShare, "", share, (AttrKeys.Share, share))));
    }
}

public sealed class PersistableKeysTests
{
    public static TheoryData<RawSignal> AllSources() =>
    [
        Junk(SignalSource.Window, "notepad", "acme.txt - Notepad"),
        Junk(SignalSource.Window, "chrome", "Acme - Google Chrome"),
        Junk(SignalSource.BrowserTab, "chrome", "Acme - Google Chrome"),
        Junk(SignalSource.TerminalTab, "windowsterminal", "jan@srv-acme-web01: ~"),
        Junk(SignalSource.Rdp, "mstsc", "srv-acme-db01 - Remote Desktop Connection"),
        Junk(SignalSource.Ssh, "putty", "srv-acme-web01 - PuTTY"),
        Junk(SignalSource.OfficeDoc, "excel", "Budget.xlsx - Excel"),
        Junk(SignalSource.ExplorerPath, "explorer", @"C:\Clients\Acme"),
        Junk(SignalSource.Vpn, "", "Acme VPN"),
        Junk(SignalSource.SmbShare, "", @"\\fs01\projects"),
    ];

    [Theory]
    [MemberData(nameof(AllSources))]
    public void Only_persistable_keys_survive(RawSignal raw)
    {
        var signal = Normalize(raw);

        Assert.All(signal.Attributes.Keys, key => Assert.True(AttrKeys.Persistable.Contains(key), key));
        Assert.All(signal.Attributes.Values, value => Assert.False(string.IsNullOrWhiteSpace(value)));
        Assert.All(signal.Attributes.Values, value => Assert.True(value.Length <= SignalNormalizer.MaxAttributeLength));
        AssertNoTrace(signal, "hunter2");
        AssertNoTrace(signal, "tracking-id-999");
        AssertNoTrace(signal, "SECRETCLASS");
    }

    private static RawSignal Junk(SignalSource source, string process, string title) => Raw(
        source,
        process,
        title,
        (AttrKeys.CommandLine, "tool.exe --password=hunter2 --flag"),
        (AttrKeys.Url, "https://acme.example/page?tracking-id-999"),
        (AttrKeys.WindowClass, "SECRETCLASS"),
        ("custom", "hunter2"),
        ("Host", "hunter2"));
}

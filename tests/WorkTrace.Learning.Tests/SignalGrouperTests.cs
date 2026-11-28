using WorkTrace.Core.Model;

namespace WorkTrace.Learning.Tests;

public sealed class SignalGrouperTests
{
    private readonly SignalGrouper _grouper = new();
    private readonly Dictionary<long, SignalFeatures> _signals = [];
    private readonly Dictionary<long, SignalUsage> _usage = [];

    private void Add(long id, SignalFeatures f, double focusedMinutes = 1)
    {
        _signals[id] = f;
        _usage[id] = new SignalUsage(id, TimeSpan.FromMinutes(focusedMinutes), TimeSpan.FromMinutes(focusedMinutes * 2), Synth.T0, 1);
    }

    private static SignalFeatures Rdp(string host) =>
        Synth.Features(SignalSource.Rdp, "mstsc", $"{host} - Podłączanie pulpitu zdalnego", Synth.Attrs((AttrKeys.Host, host)));

    private static SignalFeatures Ssh(string user, string host, string? session = null)
    {
        var attrs = Synth.Attrs((AttrKeys.Host, host), (AttrKeys.User, user));
        if (session is not null)
        {
            attrs[AttrKeys.Session] = session;
        }

        return Synth.Features(SignalSource.Ssh, "putty", $"{user}@{host}", attrs);
    }

    private static SignalFeatures Tab(string text, string domain) =>
        Synth.Features(SignalSource.BrowserTab, "chrome", text, Synth.Attrs((AttrKeys.Domain, domain)));

    private static SignalFeatures Doc(string path) =>
        Synth.Features(SignalSource.OfficeDoc, "excel", Path.GetFileName(path) + " - Excel", Synth.Attrs((AttrKeys.Path, path)));

    [Fact]
    public void SharedHost_FormsAGroup_SingletonsDoNot()
    {
        Add(1, Rdp("srv-x-01"));
        Add(2, Ssh("admin", "srv-x-01"));
        Add(3, Rdp("srv-y-02"));

        var groups = _grouper.Group(_signals, _usage);

        var g = Assert.Single(groups);
        Assert.Equal(AttrKeys.Host, g.Field);
        Assert.Equal("srv-x-01", g.Value);
        Assert.Equal([1L, 2L], g.SignalIds);
        Assert.Equal(TimeSpan.FromMinutes(2), g.TotalFocused);
    }

    [Fact]
    public void EachSignal_GoesToItsStrongestKey_Only()
    {
        // 1 and 2 share host and session; 2 and 3 share only the session.
        Add(1, Ssh("admin", "acme-db", "acme-prod"));
        Add(2, Ssh("root", "acme-db", "acme-prod"));
        Add(3, Ssh("root", "acme-app", "acme-prod"));
        Add(4, Ssh("root", "acme-web", "acme-prod"));

        var groups = _grouper.Group(_signals, _usage);

        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, g => g is { Field: AttrKeys.Host, Value: "acme-db" } && g.SignalIds.SequenceEqual([1L, 2L]));
        Assert.Contains(groups, g => g is { Field: AttrKeys.Session, Value: "acme-prod" } && g.SignalIds.SequenceEqual([3L, 4L]));
        Assert.Equal(groups.SelectMany(g => g.SignalIds).Count(), groups.SelectMany(g => g.SignalIds).Distinct().Count());
    }

    [Fact]
    public void Domain_ThenPath_DeepestSharedDirectory()
    {
        Add(1, Tab("Panel", "portal.initech.example"));
        Add(2, Tab("Zamówienia", "portal.initech.example"));
        Add(3, Doc(@"C:\Dane\Projekt Alfa\a.xlsx"));
        Add(4, Doc(@"C:\Dane\Projekt Alfa\Wersje\b.xlsx"));
        Add(5, Doc(@"C:\Dane\Inne\c.xlsx"));

        var groups = _grouper.Group(_signals, _usage);

        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, g => g is { Field: AttrKeys.Domain, Value: "portal.initech.example" } && g.SignalIds.SequenceEqual([1L, 2L]));
        Assert.Contains(groups, g => g is { Field: AttrKeys.Path, Value: @"c:\dane\projekt alfa\" } && g.SignalIds.SequenceEqual([3L, 4L]));
    }

    [Fact]
    public void RareInformativeToken_GroupsWhatNothingElseDoes_CommonWordsDoNot()
    {
        Add(1, Synth.Features(SignalSource.Window, "notepad", "zlecenie kowadlo.txt - Notatnik"));
        Add(2, Synth.Features(SignalSource.TerminalTab, "windowsterminal", "kowadlo deploy"));
        for (var i = 3; i <= 10; i++)
        {
            Add(i, Synth.Features(SignalSource.Window, "app", $"wspolne okno {i}"));
        }

        var groups = _grouper.Group(_signals, _usage);

        var g = Assert.Single(groups);
        Assert.Equal(SignalGrouper.TokenField, g.Field);
        Assert.Equal("kowadlo", g.Value);
        Assert.Equal([1L, 2L], g.SignalIds);
    }

    [Fact]
    public void Groups_AreOrderedByTotalFocusedTime()
    {
        Add(1, Rdp("a-host"), focusedMinutes: 1);
        Add(2, Rdp("a-host"), focusedMinutes: 1);
        Add(3, Rdp("b-host"), focusedMinutes: 30);
        Add(4, Rdp("b-host"), focusedMinutes: 5);
        Add(5, Tab("x", "c.example"), focusedMinutes: 10);
        Add(6, Tab("y", "c.example"), focusedMinutes: 10);

        var groups = _grouper.Group(_signals, _usage);

        Assert.Equal(["b-host", "c.example", "a-host"], groups.Select(g => g.Value));
        Assert.Equal(TimeSpan.FromMinutes(35), groups[0].TotalFocused);
    }

    [Fact]
    public void ContextOnlySignals_AreNotGrouped_AndMissingUsageCountsAsZero()
    {
        _signals[1] = Synth.Features(SignalSource.Vpn, "", "acme-vpn", Synth.Attrs((AttrKeys.Host, "gw.acme.example")));
        _signals[2] = Synth.Features(SignalSource.SmbShare, "", @"\\fs\x", Synth.Attrs((AttrKeys.Host, "gw.acme.example")));
        _signals[3] = Rdp("gw.acme.example");
        _signals[4] = Rdp("gw.acme.example");

        var g = Assert.Single(_grouper.Group(_signals, _usage));
        Assert.Equal([3L, 4L], g.SignalIds);
        Assert.Equal(TimeSpan.Zero, g.TotalFocused);
    }
}

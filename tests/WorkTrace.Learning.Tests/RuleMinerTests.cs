using WorkTrace.Core.Model;
using MatchType = WorkTrace.Core.Model.MatchType;

namespace WorkTrace.Learning.Tests;

public sealed class RuleMinerTests
{
    private readonly RuleMiner _miner = new();

    private sealed class Data
    {
        private long _next = 1;
        public Dictionary<long, SignalFeatures> Features { get; } = [];
        public List<Assignment> Confirmed { get; } = [];

        public long Add(SignalFeatures f, long topicId, AssignmentMethod method = AssignmentMethod.Label)
        {
            var id = _next++;
            Features[id] = f;
            Confirmed.Add(new Assignment { SignalId = id, Disposition = Disposition.Topic, TopicId = topicId, Method = method });
            return id;
        }

        public MiningInput Input(IReadOnlyList<Rule>? existing = null, TrackerSettings? settings = null) => new()
        {
            Features = Features,
            Confirmed = Confirmed,
            ExistingRules = existing ?? [],
            Settings = settings ?? new TrackerSettings(),
        };
    }

    private static SignalFeatures Ssh(string user, string host) =>
        Synth.Features(SignalSource.Ssh, "putty", $"{user}@{host}: ~", Synth.Attrs((AttrKeys.Host, host), (AttrKeys.User, user)));

    private static SignalFeatures Doc(string path) =>
        Synth.Features(SignalSource.OfficeDoc, "excel", Path.GetFileName(path) + " - Excel",
            Synth.Attrs((AttrKeys.Path, path), (AttrKeys.Ext, Path.GetExtension(path).TrimStart('.'))));

    private static SignalFeatures Tab(string text, string domain) =>
        Synth.Features(SignalSource.BrowserTab, "chrome", text, Synth.Attrs((AttrKeys.Domain, domain)));

    private static NewRulePayload Payload(Suggestion s) => SuggestionPayload.Deserialize<NewRulePayload>(s.PayloadJson)!;

    private static Data HostData()
    {
        var data = new Data();
        foreach (var user in new[] { "admin", "root", "deploy" })
        {
            data.Add(Ssh(user, "srv-acme-db01"), Synth.Acme.TopicId);
        }

        foreach (var user in new[] { "admin", "root" })
        {
            data.Add(Ssh(user, "srv-globex-db01"), Synth.Globex.TopicId);
        }

        return data;
    }

    private static Data PathData()
    {
        var data = new Data();
        for (var i = 1; i <= 3; i++)
        {
            data.Add(Doc($@"C:\Klienci\Acme\Oferty\o{i}.xlsx"), Synth.Acme.TopicId);
            data.Add(Doc($@"C:\Klienci\Acme\Umowy\u{i}.docx"), Synth.Acme.TopicId);
            data.Add(Doc($@"C:\Klienci\Globex\Oferty\g{i}.xlsx"), Synth.Globex.TopicId);
        }

        return data;
    }

    [Fact]
    public void Host_WithEnoughSupport_IsProposed_BelowSupportIsNot()
    {
        var suggestions = _miner.Mine(HostData().Input());

        var s = Assert.Single(suggestions);
        var payload = Payload(s);
        Assert.Equal(SuggestionKind.NewRule, s.Kind);
        Assert.Equal(Synth.Acme.TopicId, s.TopicId);
        Assert.Equal(RuleField.Host, payload.Rule.Field);
        Assert.Equal(MatchType.Equals, payload.Rule.Match);
        Assert.Equal("srv-acme-db01", payload.Rule.Pattern);
        Assert.Equal(3, payload.Support);
        Assert.Equal(1.0, payload.Purity);
        Assert.Equal(1.0, s.Confidence);
    }

    [Fact]
    public void Suggestion_HasRulePayload_DedupKey_AndPolishEvidence()
    {
        var s = Assert.Single(_miner.Mine(HostData().Input()));
        var rule = Payload(s).Rule;

        Assert.Equal(RuleAction.AssignTopic, rule.Action);
        Assert.Equal(RuleOrigin.Mined, rule.Origin);
        Assert.Equal(200, rule.Priority);
        Assert.Equal(Synth.Acme.TopicId, rule.TopicId);
        Assert.Null(rule.Source);
        Assert.True(rule.Enabled);
        Assert.Equal("rule:AssignTopic:*:Host:Equals:srv-acme-db01:1", s.DedupKey);
        Assert.Equal(DedupKeys.Rule(rule), s.DedupKey);
        Assert.Contains("potwierdzonych sygnałów", s.Evidence);
        Assert.Contains("srv-acme-db01", s.Evidence);
    }

    [Theory]
    [InlineData(19, 1, true)]  // purity 0.95: qualifies
    [InlineData(18, 2, false)] // purity 0.90: does not
    public void Purity_Threshold(int acme, int globex, bool expected)
    {
        var data = new Data();
        for (var i = 0; i < acme; i++)
        {
            data.Add(Tab($"Strona {i}", "acme.example"), Synth.Acme.TopicId);
        }

        for (var i = 0; i < globex; i++)
        {
            data.Add(Tab($"Strona {100 + i}", "acme.example"), Synth.Globex.TopicId);
        }

        var suggestions = _miner.Mine(data.Input());

        if (expected)
        {
            var s = Assert.Single(suggestions);
            var payload = Payload(s);
            Assert.Equal(RuleField.Domain, payload.Rule.Field);
            Assert.Equal("acme.example", payload.Rule.Pattern);
            Assert.Equal(20, payload.Support);
            Assert.Equal(0.95, payload.Purity, 6);
            Assert.Equal(Synth.Acme.TopicId, s.TopicId);
        }
        else
        {
            Assert.Empty(suggestions);
        }
    }

    [Fact]
    public void SupportThreshold_FromSettings()
    {
        var suggestions = _miner.Mine(HostData().Input(settings: new TrackerSettings { RuleMiningMinSupport = 2 }));

        Assert.Contains(suggestions, s => Payload(s).Rule.Pattern == "srv-globex-db01");
        Assert.Contains(suggestions, s => Payload(s).Rule.Pattern == "srv-acme-db01");
    }

    [Fact]
    public void PathPrefix_MostGeneralPureLevel_IsProposed_MoreSpecificSuppressed()
    {
        var suggestions = _miner.Mine(PathData().Input());

        var patterns = suggestions.Select(s => (Payload(s).Rule.Field, Payload(s).Rule.Match, Payload(s).Rule.Pattern, s.TopicId)).ToList();
        Assert.Equal(2, patterns.Count);
        Assert.Contains((RuleField.Path, MatchType.Prefix, @"c:\klienci\acme\", (long?)Synth.Acme.TopicId), patterns);
        Assert.Contains((RuleField.Path, MatchType.Prefix, @"c:\klienci\globex\", (long?)Synth.Globex.TopicId), patterns);
        Assert.Equal(6, Payload(suggestions.Single(s => s.TopicId == Synth.Acme.TopicId)).Support);
    }

    [Fact]
    public void TabAddress_MostGeneralPureLevel_IsProposed_WhenTheDomainServesTwoTopics()
    {
        static SignalFeatures Page(string text, string address) =>
            Synth.Features(SignalSource.BrowserTab, "chrome", text,
                Synth.Attrs((AttrKeys.Domain, address[..address.IndexOf('/')]), (AttrKeys.Path, address)));

        var data = new Data();
        for (var i = 1; i <= 3; i++)
        {
            data.Add(Page($"Strona a{i}", $"code.acme.example/acme/billing/issues/{i}/"), Synth.Acme.TopicId);
            data.Add(Page($"Strona b{i}", "code.acme.example/acme/billing/actions/runs/{id}/"), Synth.Acme.TopicId);
            data.Add(Page($"Strona c{i}", $"code.acme.example/globex/portal/pull/{i}/"), Synth.Globex.TopicId);
        }

        var suggestions = _miner.Mine(data.Input());

        var patterns = suggestions.Select(s => (Payload(s).Rule.Field, Payload(s).Rule.Match, Payload(s).Rule.Pattern, s.TopicId)).ToList();
        Assert.Equal(2, patterns.Count);
        Assert.Contains((RuleField.Path, MatchType.Prefix, "code.acme.example/acme/", (long?)Synth.Acme.TopicId), patterns);
        Assert.Contains((RuleField.Path, MatchType.Prefix, "code.acme.example/globex/", (long?)Synth.Globex.TopicId), patterns);
        Assert.Equal(6, Payload(suggestions.Single(s => s.TopicId == Synth.Acme.TopicId)).Support);
        Assert.Contains("Ścieżka zaczynająca się od „code.acme.example/acme/”", suggestions.Single(s => s.TopicId == Synth.Acme.TopicId).Evidence);
    }

    [Fact]
    public void Token_AcrossSources_BecomesTextContainsRule()
    {
        var data = new Data();
        data.Add(Synth.Features(SignalSource.Window, "notepad", "Rakieta szkic.txt - Notatnik"), Synth.Acme.TopicId);
        data.Add(Tab("Projekt Rakieta - wiki", "wiki.example"), Synth.Acme.TopicId);
        data.Add(Doc(@"D:\Robocze\Rakieta budżet.xlsx"), Synth.Acme.TopicId);
        data.Add(Synth.Features(SignalSource.TerminalTab, "windowsterminal", "rakieta build"), Synth.Acme.TopicId);
        data.Add(Tab("Lista zadań - wiki", "wiki.example"), Synth.Globex.TopicId);
        data.Add(Doc(@"D:\Robocze\Laser plan.xlsx"), Synth.Globex.TopicId);

        var suggestions = _miner.Mine(data.Input());

        var s = Assert.Single(suggestions);
        var rule = Payload(s).Rule;
        Assert.Equal(RuleField.Text, rule.Field);
        Assert.Equal(MatchType.Contains, rule.Match);
        Assert.Equal("rakieta", rule.Pattern);
        Assert.Equal(4, Payload(s).Support);
        Assert.Equal("rule:AssignTopic:*:Text:Contains:rakieta:1", s.DedupKey);
    }

    [Fact]
    public void ExistingRule_WithTheSamePattern_SuppressesTheProposal_EvenDisabledOrDifferentCase()
    {
        var existing = new Rule
        {
            Id = 7, Action = RuleAction.AssignTopic, TopicId = Synth.Acme.TopicId, Field = RuleField.Host,
            Match = MatchType.Equals, Pattern = "SRV-ACME-DB01", Enabled = false,
        };

        Assert.Empty(_miner.Mine(HostData().Input([existing])));
    }

    [Fact]
    public void ExistingBroaderRule_SuppressesWhatItCovers_OthersStillProposed()
    {
        var existing = new Rule
        {
            Id = 8, Action = RuleAction.AssignTopic, TopicId = Synth.Acme.TopicId, Field = RuleField.Path,
            Match = MatchType.Prefix, Pattern = @"C:\Klienci\Acme",
        };

        var suggestions = _miner.Mine(PathData().Input([existing]));

        var s = Assert.Single(suggestions);
        Assert.Equal(@"c:\klienci\globex\", Payload(s).Rule.Pattern);
    }

    [Fact]
    public void OnlyUnscopedLabelOrRuleAssignments_Count()
    {
        var data = new Data();
        foreach (var user in new[] { "admin", "root", "deploy" })
        {
            var id = data.Add(Ssh(user, "srv-acme-db01"), Synth.Acme.TopicId);
            data.Confirmed[^1] = data.Confirmed[^1] with { Method = AssignmentMethod.Model };
            data.Confirmed.Add(new Assignment
            {
                SignalId = id, Disposition = Disposition.Topic, TopicId = Synth.Acme.TopicId, Method = AssignmentMethod.Label,
                FromUtc = Synth.T0, ToUtc = Synth.T0.AddHours(1),
            });
        }

        Assert.Empty(_miner.Mine(data.Input()));
    }

    [Fact]
    public void RuleHits_CountAsConfirmed()
    {
        var data = new Data();
        foreach (var user in new[] { "admin", "root", "deploy" })
        {
            data.Add(Ssh(user, "acme-prod-01"), Synth.Acme.TopicId, AssignmentMethod.Rule);
        }

        Assert.Contains(_miner.Mine(data.Input()), s => Payload(s).Rule.Pattern == "acme-prod-01");
    }
}

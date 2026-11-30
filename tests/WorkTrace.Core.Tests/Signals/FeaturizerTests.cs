using Microsoft.Extensions.DependencyInjection;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Classification;
using WorkTrace.Core.Model;
using WorkTrace.Core.Rules;
using WorkTrace.Core.Signals;

namespace WorkTrace.Core.Tests.Signals;

public sealed class FeaturizerTests
{
    private readonly SignalFeaturizer featurizer = new();

    internal static Signal Stored(long id, SignalSource source, string process, string displayName, PrivacyClass privacy = PrivacyClass.Business, params (string Key, string Value)[] attributes) => new()
    {
        Id = id,
        Identity = new SignalKey(source, process, displayName.ToLowerInvariant()),
        DisplayName = displayName,
        Privacy = privacy,
        Attributes = attributes.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
        FirstSeenUtc = DateTimeOffset.UnixEpoch,
        LastSeenUtc = DateTimeOffset.UnixEpoch,
    };

    [Fact]
    public void Facts_use_the_display_name()
    {
        var signal = Stored(1, SignalSource.Rdp, "mstsc", "srv-acme-db01", attributes: [(AttrKeys.Host, "srv-acme-db01")]);

        var facts = featurizer.FactsOf(signal);

        Assert.Equal(SignalSource.Rdp, facts.Source);
        Assert.Equal("mstsc", facts.Process);
        Assert.Equal("srv-acme-db01", facts.Text);
        Assert.Equal("srv-acme-db01", facts.Attributes[AttrKeys.Host]);
    }

    [Fact]
    public void Rdp_tokens()
    {
        var signal = Stored(1, SignalSource.Rdp, "mstsc", "srv-acme-db01", attributes: [(AttrKeys.Host, "SRV-ACME-DB01"), (AttrKeys.Ip, "10.20.0.15")]);

        var tokens = featurizer.Build(signal).Tokens;

        Assert.Contains("src:rdp", tokens);
        Assert.Contains("proc:mstsc", tokens);
        Assert.Contains("host:srv-acme-db01", tokens);
        Assert.Contains("ip:10.20.0.15", tokens);
        Assert.Contains("acme", tokens);
        Assert.Contains("db01", tokens);
        Assert.Equal(tokens.Count, tokens.Distinct().Count());
    }

    [Fact]
    public void Office_tokens_include_extension_and_ancestor_directories()
    {
        var signal = Stored(2, SignalSource.OfficeDoc, "excel", "Budget 2024.xlsx", attributes:
        [
            (AttrKeys.Path, @"C:\Clients\Acme\Finance\Budget 2024.xlsx"),
            (AttrKeys.File, "Budget 2024.xlsx"),
            (AttrKeys.Ext, "xlsx"),
            (AttrKeys.App, "excel"),
        ]);

        var tokens = featurizer.Build(signal).Tokens;

        Assert.Contains("ext:xlsx", tokens);
        Assert.Contains("file:budget_2024.xlsx", tokens);
        Assert.Contains(@"path:c:\clients\acme\finance\budget_2024.xlsx", tokens);
        Assert.Contains(@"dir:c:\clients", tokens);
        Assert.Contains(@"dir:c:\clients\acme", tokens);
        Assert.Contains(@"dir:c:\clients\acme\finance", tokens);
        Assert.DoesNotContain(tokens, token => token.StartsWith("dir:", StringComparison.Ordinal) && token.EndsWith(".xlsx", StringComparison.Ordinal));
        Assert.Contains("app:excel", tokens);
        Assert.Contains("src:officedoc", tokens);
        Assert.DoesNotContain(tokens, token => token.Any(char.IsWhiteSpace));
    }

    [Fact]
    public void Unc_directories_start_at_the_share()
    {
        var signal = Stored(3, SignalSource.ExplorerPath, "explorer", @"\\fs01\projects\Acme\2024", attributes:
            [(AttrKeys.Path, @"\\fs01\projects\Acme\2024"), (AttrKeys.Share, @"\\fs01\projects")]);

        var tokens = featurizer.Build(signal).Tokens;

        Assert.Contains(@"share:\\fs01\projects", tokens);
        Assert.Contains(@"dir:\\fs01\projects\acme", tokens);
    }

    [Fact]
    public void A_tab_address_gives_a_token_for_each_of_its_first_levels()
    {
        var page = Stored(5, SignalSource.BrowserTab, "chrome", "All workflows", PrivacyClass.Unknown,
            [(AttrKeys.Domain, "code.acme.example"), (AttrKeys.Path, "code.acme.example/Acme/billing/actions/runs/{id}/")]);
        var start = Stored(6, SignalSource.BrowserTab, "chrome", "acme/billing", PrivacyClass.Unknown,
            [(AttrKeys.Domain, "code.acme.example"), (AttrKeys.Path, "code.acme.example/Acme/billing/")]);

        var tokens = featurizer.Build(page).Tokens;
        var startTokens = featurizer.Build(start).Tokens;

        Assert.Contains("path:code.acme.example/acme/billing/actions/runs/{id}/", tokens);
        Assert.Equal(
            ["dir:code.acme.example/acme", "dir:code.acme.example/acme/billing", "dir:code.acme.example/acme/billing/actions", "dir:code.acme.example/acme/billing/actions/runs"],
            tokens.Where(token => token.StartsWith("dir:", StringComparison.Ordinal)));
        Assert.Contains("billing", tokens);
        // The start page of the repository shares a level with the pages below it.
        Assert.Contains("dir:code.acme.example/acme/billing", startTokens);
    }

    [Fact]
    public void A_shell_folder_is_not_taken_for_a_tab_address()
    {
        var signal = Stored(7, SignalSource.TerminalTab, "windowsterminal", "~/src/acme/", attributes: [(AttrKeys.Path, "~/src/acme/")]);

        Assert.DoesNotContain(featurizer.Build(signal).Tokens, token => token.StartsWith("dir:", StringComparison.Ordinal));
    }

    [Fact]
    public void Domain_tokens_include_parent_domains()
    {
        var signal = Stored(4, SignalSource.BrowserTab, "chrome", "Board", PrivacyClass.Unknown, [(AttrKeys.Domain, "jira.eu.acme.example")]);

        var tokens = featurizer.Build(signal).Tokens;

        Assert.Contains("domain:jira.eu.acme.example", tokens);
        Assert.Contains("domain:eu.acme.example", tokens);
        Assert.Contains("domain:acme.example", tokens);
        Assert.DoesNotContain("domain:example", tokens);
        Assert.Contains("src:browsertab", tokens);
    }

    [Fact]
    public void Session_with_spaces_is_squashed()
    {
        var signal = Stored(5, SignalSource.Ssh, "putty", "Acme Prod", attributes: [(AttrKeys.Session, "Acme  Prod")]);

        Assert.Contains("session:acme_prod", featurizer.Build(signal).Tokens);
    }

    [Fact]
    public void Context_tokens_are_passed_through_normalized()
    {
        var signal = Stored(6, SignalSource.Window, "notepad", "notes");

        var features = featurizer.Build(signal, ["vpn:Acme-VPN", "vpn:acme-vpn", " ", "share:fs01"]);

        Assert.Equal(["vpn:acme-vpn", "share:fs01"], features.ContextTokens);
        Assert.Equal("notes", features.Text);
        Assert.Equal(SignalSource.Window, features.Source);
    }

    [Fact]
    public void No_context_gives_an_empty_list()
    {
        Assert.Empty(featurizer.Build(Stored(7, SignalSource.Window, "notepad", "notes")).ContextTokens);
    }

    [Fact]
    public void Tokenizer_splits_hosts()
    {
        Assert.Equal(
            new[] { "srv-acme-db01", "srv", "acme", "db", "01", "db01" }.Order(),
            Tokenizer.Tokenize("srv-acme-db01").Order());
        Assert.Empty(Tokenizer.Tokenize("  "));
        Assert.Contains("billing", Tokenizer.Tokenize("AcmeBilling.sln"));
    }
}

public sealed class RegistrationTests
{
    [Fact]
    public void Add_work_trace_signals_registers_singletons_once()
    {
        var services = new ServiceCollection();

        services.AddWorkTraceSignals();
        services.AddWorkTraceSignals();

        foreach (var (service, implementation) in new[]
        {
            (typeof(IRuleMatcher), typeof(RuleMatcher)),
            (typeof(ISignalNormalizer), typeof(SignalNormalizer)),
            (typeof(ISignalFeaturizer), typeof(SignalFeaturizer)),
            (typeof(IClassificationPipeline), typeof(ClassificationPipeline)),
        })
        {
            var descriptor = Assert.Single(services, d => d.ServiceType == service);
            Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
            Assert.Equal(implementation, descriptor.ImplementationType);
        }
    }
}

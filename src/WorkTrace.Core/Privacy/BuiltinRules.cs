using WorkTrace.Core.Model;
using MatchType = WorkTrace.Core.Model.MatchType;

namespace WorkTrace.Core.Privacy;

/// <summary>
/// Starter privacy-gate rules seeded into the rule store on first run (Origin = Builtin) and editable afterwards.
/// MarkBusiness for well-known work and infrastructure processes; MarkPrivate for banking, personal mail,
/// social and similar domains and title keywords.
/// The signature is a frozen contract; the list itself is owned by the signals/privacy work package.
/// </summary>
/// <remarks>
/// Every rule has Id 0 (the store assigns ids), Origin Builtin and Priority <see cref="Priority"/>, so user rules
/// (default priority 100) win. MarkPrivate rules come first in the list. Domain rules use Field Domain with
/// Match Suffix, which the matcher evaluates on label boundaries ("mbank.pl" matches "online.mbank.pl" but not
/// "notmbank.pl"). No title keywords: they misfire on work content (a client's "bank" project, a "dating" app).
/// </remarks>
public static class BuiltinRules
{
    public const int Priority = 900;

    /// <summary>Work and infrastructure tools (process names, lower-case, without ".exe").</summary>
    public static IReadOnlyList<string> BusinessProcesses { get; } =
    [
        // Remote access and transfer.
        "mstsc", "msrdc", "rdcman", "mremoteng", "royalts", "putty", "puttytel", "kitty", "plink", "pageant",
        "winscp", "filezilla", "mobaxterm", "securecrt", "ssh", "vmconnect", "virtmgmt", "vmware", "vmrc",
        "virtualbox", "anydesk", "teamviewer",
        // Shells and terminals.
        "windowsterminal", "openconsole", "conhost", "cmd", "powershell", "pwsh", "powershell_ise", "wsl", "bash",
        // Editors and IDEs.
        "code", "devenv", "rider64", "idea64", "pycharm64", "goland64", "webstorm64", "datagrip64", "clion64",
        "notepad", "notepad++", "sublime_text",
        // Databases and API tools.
        "ssms", "azuredatastudio", "dbeaver", "heidisql", "sqldeveloper", "postman", "insomnia", "wireshark",
        // Office and communication.
        "excel", "winword", "powerpnt", "outlook", "onenote", "msaccess", "visio", "winproj", "ms-teams", "teams",
        // Windows administration.
        "explorer", "mmc", "regedit", "taskmgr", "perfmon", "eventvwr", "compmgmt", "gpmc", "dsac",
        "servermanager", "procexp", "procexp64", "procmon", "procmon64",
    ];

    /// <summary>Personal domains: banking and payments, webmail, social and messengers, health, dating, adult.</summary>
    public static IReadOnlyList<(string Domain, string Category)> PrivateDomains { get; } = Build(
        ("Bankowość", [
            // Polish banks and payments.
            "pkobp.pl", "ipko.pl", "inteligo.pl", "mbank.pl", "santander.pl", "pekao.com.pl", "pekao24.pl",
            "ing.pl", "ingbank.pl", "bankmillennium.pl", "aliorbank.pl", "credit-agricole.pl", "citibank.pl",
            "citihandlowy.pl", "bnpparibas.pl", "velobank.pl", "getinbank.pl", "nestbank.pl", "bosbank.pl",
            "toyotabank.pl", "plusbank.pl", "ideabank.pl", "bankbps.pl", "sgb.pl", "bankpocztowy.pl",
            "envelobank.pl", "przelewy24.pl", "payu.pl", "blik.com",
            // International banks and payments.
            "revolut.com", "wise.com", "paypal.com", "n26.com", "monzo.com", "chase.com", "bankofamerica.com",
            "wellsfargo.com", "citi.com", "hsbc.com", "hsbc.co.uk", "barclays.co.uk", "lloydsbank.com",
            "natwest.com", "santander.co.uk", "deutsche-bank.de", "commerzbank.de", "sparkasse.de", "ing.com",
            "ing.de", "bnpparibas.net", "americanexpress.com", "capitalone.com", "schwab.com", "fidelity.com",
            "vanguard.com", "coinbase.com", "binance.com", "kraken.com",
        ]),
        ("Poczta prywatna", [
            "mail.google.com", "outlook.live.com", "mail.yahoo.com", "mail.aol.com", "mail.proton.me",
            "protonmail.com", "tuta.com", "tutanota.com", "gmx.net", "gmx.com", "mail.ru", "icloud.com",
            "poczta.onet.pl", "poczta.wp.pl", "poczta.o2.pl", "poczta.interia.pl", "poczta.gazeta.pl",
            "poczta.op.pl", "mail.zoho.eu",
        ]),
        ("Społeczności i komunikatory", [
            "facebook.com", "messenger.com", "instagram.com", "threads.net", "tiktok.com", "x.com", "twitter.com",
            "reddit.com", "snapchat.com", "pinterest.com", "tumblr.com", "bsky.app", "mastodon.social",
            "whatsapp.com", "web.whatsapp.com", "telegram.org", "web.telegram.org", "discord.com", "signal.org",
            "wykop.pl", "nk.pl", "vk.com",
        ]),
        ("Zdrowie", [
            "pacjent.gov.pl", "luxmed.pl", "medicover.pl", "enel.pl", "znanylekarz.pl", "diag.pl",
            "alab.com.pl", "synevo.pl", "doz.pl", "gemini.pl", "mychart.org", "mychart.com", "nhs.uk",
            "doctolib.de", "doctolib.fr", "zocdoc.com", "healthvault.com", "betterhelp.com", "talkspace.com",
        ]),
        ("Randki", [
            "tinder.com", "badoo.com", "bumble.com", "okcupid.com", "match.com", "hinge.co", "happn.com",
            "grindr.com", "sympatia.pl", "edarling.pl", "elitesingles.com", "parship.com", "parship.pl",
            "lovoo.com", "fetlife.com", "ashleymadison.com",
        ]),
        ("Treści dla dorosłych", [
            "pornhub.com", "xvideos.com", "xnxx.com", "xhamster.com", "redtube.com", "youporn.com",
            "spankbang.com", "eporner.com", "tube8.com", "onlyfans.com", "fansly.com", "chaturbate.com",
            "stripchat.com", "bongacams.com", "livejasmin.com", "cam4.com", "brazzers.com", "rule34.xxx",
        ]));

    public static IReadOnlyList<Rule> All { get; } = CreateAll();

    private static Rule[] CreateAll()
    {
        var rules = new List<Rule>();
        foreach (var (domain, category) in PrivateDomains)
        {
            rules.Add(new Rule
            {
                Id = 0,
                Action = RuleAction.MarkPrivate,
                Field = RuleField.Domain,
                Match = MatchType.Suffix,
                Pattern = domain,
                Priority = Priority,
                Origin = RuleOrigin.Builtin,
                Enabled = true,
                Note = $"Wbudowana: {category}",
            });
        }

        foreach (var process in BusinessProcesses)
        {
            rules.Add(new Rule
            {
                Id = 0,
                Action = RuleAction.MarkBusiness,
                Field = RuleField.Process,
                Match = MatchType.Equals,
                Pattern = process,
                Priority = Priority,
                Origin = RuleOrigin.Builtin,
                Enabled = true,
                Note = "Wbudowana: narzędzie pracy",
            });
        }

        return [.. rules];
    }

    private static (string, string)[] Build(params (string Category, string[] Domains)[] groups) =>
        [.. groups.SelectMany(group => group.Domains.Select(domain => (domain, group.Category)))];
}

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
/// <para>
/// The list is versioned (<see cref="Version"/>). A database remembers the version it was seeded with and later
/// receives only the entries added since (<see cref="AddedAfter"/>), so rules the user deleted do not come back.
/// Sites that are private for some people and work for others are deliberately left out: YouTube carries tutorials
/// as well as entertainment, and a private rule would make its videos impossible to assign to a topic.
/// </para>
/// </remarks>
public static class BuiltinRules
{
    public const int Priority = 900;

    /// <summary>Version of this list. Raise it when adding entries and give the new entries that version.</summary>
    public const int Version = 2;

    /// <summary>Category of the work tools in <see cref="BusinessProcesses"/>.</summary>
    public const string BusinessCategory = "Narzędzia pracy";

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

    /// <summary>Personal domains by category, with the list version that introduced the category.</summary>
    private static readonly (string Category, int Since, string[] Domains)[] PrivateDomainGroups =
    [
        ("Bankowość", 1, [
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
        ("Poczta prywatna", 1, [
            "mail.google.com", "outlook.live.com", "mail.yahoo.com", "mail.aol.com", "mail.proton.me",
            "protonmail.com", "tuta.com", "tutanota.com", "gmx.net", "gmx.com", "mail.ru", "icloud.com",
            "poczta.onet.pl", "poczta.wp.pl", "poczta.o2.pl", "poczta.interia.pl", "poczta.gazeta.pl",
            "poczta.op.pl", "mail.zoho.eu",
        ]),
        ("Społeczności i komunikatory", 1, [
            "facebook.com", "messenger.com", "instagram.com", "threads.net", "tiktok.com", "x.com", "twitter.com",
            "reddit.com", "snapchat.com", "pinterest.com", "tumblr.com", "bsky.app", "mastodon.social",
            "whatsapp.com", "web.whatsapp.com", "telegram.org", "web.telegram.org", "discord.com", "signal.org",
            "wykop.pl", "nk.pl", "vk.com",
        ]),
        ("Zdrowie", 1, [
            "pacjent.gov.pl", "luxmed.pl", "medicover.pl", "enel.pl", "znanylekarz.pl", "diag.pl",
            "alab.com.pl", "synevo.pl", "doz.pl", "gemini.pl", "mychart.org", "mychart.com", "nhs.uk",
            "doctolib.de", "doctolib.fr", "zocdoc.com", "healthvault.com", "betterhelp.com", "talkspace.com",
        ]),
        ("Randki", 1, [
            "tinder.com", "badoo.com", "bumble.com", "okcupid.com", "match.com", "hinge.co", "happn.com",
            "grindr.com", "sympatia.pl", "edarling.pl", "elitesingles.com", "parship.com", "parship.pl",
            "lovoo.com", "fetlife.com", "ashleymadison.com",
        ]),
        ("Treści dla dorosłych", 1, [
            "pornhub.com", "xvideos.com", "xnxx.com", "xhamster.com", "redtube.com", "youporn.com",
            "spankbang.com", "eporner.com", "tube8.com", "onlyfans.com", "fansly.com", "chaturbate.com",
            "stripchat.com", "bongacams.com", "livejasmin.com", "cam4.com", "brazzers.com", "rule34.xxx",
        ]),
        ("Rozrywka", 2, [
            "netflix.com", "twitch.tv", "spotify.com",
        ]),
    ];

    /// <summary>Personal applications (process names): their window titles would otherwise queue up for triage.</summary>
    private static readonly (string Process, string Category, int Since)[] PrivateProcessEntries =
    [
        // The desktop player puts the current track into its window title, one new title per song.
        ("spotify", "Rozrywka", 2),
    ];

    /// <summary>Personal domains: banking and payments, webmail, social and messengers, health, dating, adult, entertainment.</summary>
    public static IReadOnlyList<(string Domain, string Category)> PrivateDomains { get; } =
        [.. PrivateDomainGroups.SelectMany(group => group.Domains.Select(domain => (domain, group.Category)))];

    /// <summary>Personal applications (process names, lower-case, without ".exe").</summary>
    public static IReadOnlyList<string> PrivateProcesses { get; } = [.. PrivateProcessEntries.Select(entry => entry.Process)];

    private static readonly (Rule Rule, int Since, string Category)[] Entries = CreateEntries();

    private static readonly Dictionary<(RuleField Field, string Pattern), string> CategoryByTarget = CreateCategoryIndex();

    public static IReadOnlyList<Rule> All { get; } = [.. Entries.Select(entry => entry.Rule)];

    /// <summary>The categories in list order: the private ones, then <see cref="BusinessCategory"/>.</summary>
    public static IReadOnlyList<string> Categories { get; } = [.. Entries.Select(entry => entry.Category).Distinct()];

    /// <summary>The rules that joined the list after <paramref name="version"/>, in list order.</summary>
    public static IReadOnlyList<Rule> AddedAfter(int version) =>
        [.. Entries.Where(entry => entry.Since > version).Select(entry => entry.Rule)];

    /// <summary>
    /// The category of a seeded rule ("Bankowość", "Narzędzia pracy"), found by what the rule targets, so it
    /// survives edits of the note, the action or the priority. Null for a rule that is not a builtin entry: the
    /// user's own, or a seeded one whose field or pattern was changed.
    /// </summary>
    public static string? CategoryOf(Rule rule) =>
        rule.Origin == RuleOrigin.Builtin
        && CategoryByTarget.TryGetValue((rule.Field, rule.Pattern.Trim().ToLowerInvariant()), out var category)
            ? category
            : null;

    private static (Rule, int, string)[] CreateEntries()
    {
        var entries = new List<(Rule, int, string)>();
        foreach (var (category, since, domains) in PrivateDomainGroups)
        {
            foreach (var domain in domains)
            {
                entries.Add((Private(RuleField.Domain, MatchType.Suffix, domain, category), since, category));
            }
        }

        foreach (var (process, category, since) in PrivateProcessEntries)
        {
            entries.Add((Private(RuleField.Process, MatchType.Equals, process, category), since, category));
        }

        foreach (var process in BusinessProcesses)
        {
            entries.Add((new Rule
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
            }, 1, BusinessCategory));
        }

        return [.. entries];
    }

    private static Dictionary<(RuleField, string), string> CreateCategoryIndex()
    {
        var index = new Dictionary<(RuleField, string), string>();
        foreach (var (rule, _, category) in Entries)
        {
            index.TryAdd((rule.Field, rule.Pattern), category);
        }

        return index;
    }

    private static Rule Private(RuleField field, MatchType match, string pattern, string category) => new()
    {
        Id = 0,
        Action = RuleAction.MarkPrivate,
        Field = field,
        Match = match,
        Pattern = pattern,
        Priority = Priority,
        Origin = RuleOrigin.Builtin,
        Enabled = true,
        Note = $"Wbudowana: {category}",
    };
}

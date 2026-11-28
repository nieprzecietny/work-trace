using System.Globalization;
using WorkTrace.Core.Model;
using WorkTrace.Core.Signals;

namespace WorkTrace.Learning.Tests;

/// <summary>Invented clients and signals. Nothing here is real desktop content.</summary>
internal static class Synth
{
    public sealed record Client(
        long TopicId,
        string Name,
        string Domain,
        string Share,
        string DocRoot,
        string Vpn,
        string[] Keywords);

    public static readonly Client Acme = new(1, "acme", "acme.example", @"\\fs-acme\projekty", @"C:\Klienci\Acme", "acme-vpn",
        ["rakieta", "kowadlo", "magnes", "pulapka"]);

    public static readonly Client Globex = new(2, "globex", "globex.example", @"\\fs-globex\dane", @"C:\Klienci\Globex", "globex-vpn",
        ["hamak", "cyprys", "wulkan", "laser"]);

    public static readonly Client Initech = new(3, "initech", "initech.example", @"\\fs-initech\wspolne", @"D:\Projekty\Initech", "initech-vpn",
        ["tps", "zszywacz", "drukarka", "okladka"]);

    public static readonly Client[] Clients = [Acme, Globex, Initech];

    private static readonly string[] GenericWords = ["raport", "oferta", "notatki", "spotkanie", "faktura", "plan", "harmonogram", "zestawienie"];
    private static readonly string[] Roles = ["db", "app", "web", "sql", "rdg"];
    private static readonly string[] Envs = ["prod", "test", "dev"];
    private static readonly string[] SubDirs = ["Oferty", "Umowy", "Raporty", "Dokumentacja"];

    /// <summary>Builds features the way the featurizer does: text and attribute tokens plus field-prefixed tokens.</summary>
    public static SignalFeatures Features(
        SignalSource source,
        string process,
        string text,
        IReadOnlyDictionary<string, string>? attributes = null,
        params string[] context)
    {
        attributes ??= new Dictionary<string, string>();
        var tokens = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string t)
        {
            if (seen.Add(t))
            {
                tokens.Add(t);
            }
        }

        foreach (var t in Tokenizer.Tokenize(text))
        {
            Add(t);
        }

        foreach (var (key, value) in attributes)
        {
            foreach (var t in Tokenizer.Tokenize(value))
            {
                Add(t);
            }

            if (key is AttrKeys.Host or AttrKeys.Domain or AttrKeys.Share or AttrKeys.Session or AttrKeys.Ext or AttrKeys.App or AttrKeys.User)
            {
                Add($"{key}:{value.ToLowerInvariant()}");
            }
        }

        Add("src:" + source.ToString().ToLowerInvariant());
        if (process.Length > 0)
        {
            Add("proc:" + process);
        }

        return new SignalFeatures(source, process, text, attributes, tokens, context);
    }

    public static Dictionary<string, string> Attrs(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    /// <summary>One random signal of the client, from one of six source kinds; about a sixth are weak (keyword only).</summary>
    public static SignalFeatures Random(Client c, Random rng)
    {
        string Pick(string[] items) => items[rng.Next(items.Length)];
        var n = rng.Next(1, 99).ToString("00", CultureInfo.InvariantCulture);
        var kw = Pick(c.Keywords);
        var generic = Pick(GenericWords);
        string[] Ctx(double p) => rng.NextDouble() < p ? [$"vpn:{c.Vpn}"] : [];

        switch (rng.Next(6))
        {
            case 0:
            {
                var host = $"srv-{c.Name}-{Pick(Roles)}{n}";
                return Features(SignalSource.Rdp, "mstsc", $"{host} - Podłączanie pulpitu zdalnego",
                    Attrs((AttrKeys.Host, host)), Ctx(0.6));
            }
            case 1:
            {
                var env = Pick(Envs);
                var host = $"{c.Name}-{env}-{n}";
                return Features(SignalSource.Ssh, "putty", $"admin@{host}: ~",
                    Attrs((AttrKeys.Host, host), (AttrKeys.User, "admin"), (AttrKeys.Session, $"{c.Name}-{env}")), Ctx(0.6));
            }
            case 2:
            {
                var file = $"{generic} {kw} {n}.xlsx";
                var path = $@"{c.DocRoot}\{Pick(SubDirs)}\{file}";
                return Features(SignalSource.OfficeDoc, "excel", $"{file} - Excel",
                    Attrs((AttrKeys.Path, path), (AttrKeys.File, file), (AttrKeys.Ext, "xlsx")), Ctx(0.3));
            }
            case 3:
            {
                var domain = rng.Next(2) == 0 ? c.Domain : $"portal.{c.Domain}";
                return Features(SignalSource.BrowserTab, "chrome", $"Panel {generic} {kw}",
                    Attrs((AttrKeys.Domain, domain)), Ctx(0.3));
            }
            case 4:
            {
                var path = $@"{c.Share}\{Pick(SubDirs)}\{kw}";
                return Features(SignalSource.ExplorerPath, "explorer", $"{kw} - Eksplorator plików",
                    Attrs((AttrKeys.Path, path), (AttrKeys.Share, c.Share)), Ctx(0.5));
            }
            default:
                // Weak: only a project keyword in a generic notepad window.
                return Features(SignalSource.Window, "notepad", $"{generic} {kw} {n}.txt - Notatnik",
                    Attrs((AttrKeys.Ext, "txt")), Ctx(0.2));
        }
    }

    public static List<TrainingExample> Examples(int perClient, int seed, params Client[] clients)
    {
        var rng = new Random(seed);
        var result = new List<TrainingExample>();
        for (var i = 0; i < perClient; i++)
        {
            foreach (var c in clients.Length == 0 ? Clients : clients)
            {
                result.Add(new TrainingExample(Random(c, rng), c.TopicId));
            }
        }

        return result;
    }

    public static Signal Signal(long id, SignalSource source, string key, PrivacyClass privacy = PrivacyClass.Business,
        IReadOnlyDictionary<string, string>? attributes = null, string process = "") => new()
    {
        Id = id,
        Identity = new SignalKey(source, process, key),
        DisplayName = key,
        Privacy = privacy,
        Attributes = attributes ?? new Dictionary<string, string>(),
        FirstSeenUtc = T0,
        LastSeenUtc = T0,
    };

    public static readonly DateTimeOffset T0 = new(2026, 3, 2, 8, 0, 0, TimeSpan.Zero);

    public static DateTimeOffset At(double minutes) => T0.AddMinutes(minutes);
}

using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Core.Signals;

/// <summary>
/// Builds rule facts and learner features from a stored signal.
///
/// Token scheme (<see cref="SignalFeatures.Tokens"/>, distinct, in this order; the learner consumes it as-is):
/// <list type="number">
/// <item>Plain tokens of the display name, then of every attribute value (attributes in ordinal key order),
/// produced by <see cref="Tokenizer.Tokenize"/>: lower-case words, their alphanumeric runs and case/digit parts.</item>
/// <item><c>src:{source}</c> — the source enum name in lower case: <c>src:window</c>, <c>src:browsertab</c>,
/// <c>src:terminaltab</c>, <c>src:rdp</c>, <c>src:ssh</c>, <c>src:vpn</c>, <c>src:officedoc</c>,
/// <c>src:explorerpath</c>, <c>src:smbshare</c>.</item>
/// <item><c>proc:{process}</c> when the process is not empty (<c>proc:mstsc</c>).</item>
/// <item><c>{key}:{value}</c> for every attribute (keys from <see cref="AttrKeys"/>, ordinal key order):
/// <c>host:srv-acme-db01</c>, <c>user:admin</c>, <c>domain:jira.acme.example</c>, <c>path:c:\clients\acme\budget.xlsx</c>,
/// <c>share:\\fs01\projects</c>, <c>session:acme_prod</c>, <c>ip:10.20.0.5</c>, <c>port:2222</c>,
/// <c>adapter:acme_vpn</c>, <c>app:excel</c>, <c>file:budget.xlsx</c>, <c>ext:xlsx</c>.</item>
/// <item>Derived keys: <c>domain:{parent}</c> for each parent domain with at least two labels
/// (<c>domain:acme.example</c> for <c>jira.acme.example</c>) and <c>dir:{ancestor}</c> for the first four
/// ancestor directories of a file-system path (<c>dir:c:\clients</c>, <c>dir:c:\clients\acme</c>) or the first
/// four levels of a browser tab's address (<c>dir:code.acme.example/acme</c>, <c>dir:code.acme.example/acme/billing</c>).</item>
/// </list>
/// Prefixed values are lower-case with every run of whitespace replaced by a single '_', so a token never
/// contains a space. Context tokens are passed through lower-cased and de-duplicated.
/// </summary>
public sealed class SignalFeaturizer : ISignalFeaturizer
{
    private const int MaxDirDepth = 4;

    public SignalFacts FactsOf(Signal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return new SignalFacts(signal.Source, signal.Identity.Process ?? "", signal.DisplayName ?? "", signal.Attributes);
    }

    public SignalFeatures Build(Signal signal, IReadOnlyList<string>? contextTokens = null)
    {
        ArgumentNullException.ThrowIfNull(signal);
        var tokens = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string token)
        {
            if (token.Length > 0 && seen.Add(token))
            {
                tokens.Add(token);
            }
        }

        var attributes = signal.Attributes
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToList();

        foreach (var token in Tokenizer.Tokenize(signal.DisplayName))
        {
            Add(token);
        }

        foreach (var (_, value) in attributes)
        {
            foreach (var token in Tokenizer.Tokenize(value))
            {
                Add(token);
            }
        }

        Add(Prefixed("src", signal.Source.ToString()));
        if (!string.IsNullOrWhiteSpace(signal.Identity.Process))
        {
            Add(Prefixed("proc", signal.Identity.Process));
        }

        foreach (var (key, value) in attributes)
        {
            Add(Prefixed(key, value));
        }

        foreach (var (key, value) in attributes)
        {
            if (key == AttrKeys.Domain)
            {
                foreach (var parent in ParentDomains(value))
                {
                    Add(Prefixed("domain", parent));
                }
            }
            else if (key == AttrKeys.Path)
            {
                foreach (var dir in AncestorDirectories(value))
                {
                    Add(Prefixed("dir", dir));
                }
            }
        }

        var context = new List<string>();
        if (contextTokens is not null)
        {
            var contextSeen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var token in contextTokens)
            {
                if (!string.IsNullOrWhiteSpace(token))
                {
                    var normalized = Squash(token);
                    if (contextSeen.Add(normalized))
                    {
                        context.Add(normalized);
                    }
                }
            }
        }

        return new SignalFeatures(
            signal.Source,
            signal.Identity.Process ?? "",
            signal.DisplayName ?? "",
            signal.Attributes,
            tokens,
            context);
    }

    /// <summary>"{prefix}:{value}" lower-case with whitespace squashed to '_'.</summary>
    public static string Prefixed(string prefix, string value) => $"{prefix}:{Squash(value)}";

    private static string Squash(string value) =>
        string.Join('_', value.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static IEnumerable<string> ParentDomains(string domain)
    {
        var labels = domain.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length < 3 || SignalText.IsIPv4(domain))
        {
            yield break;
        }

        for (var i = 1; i <= labels.Length - 2; i++)
        {
            yield return string.Join('.', labels[i..]);
        }
    }

    private static IEnumerable<string> AncestorDirectories(string path)
    {
        var separator = path.Contains('\\') ? '\\' : '/';
        var levels = false;
        string prefix;
        string rest;
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = path[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3)
            {
                yield break;
            }

            prefix = $@"\\{parts[0]}\{parts[1]}";
            rest = string.Join('\\', parts[2..]);
        }
        else if (path.Length >= 3 && path[1] == ':' && path[2] == '\\')
        {
            prefix = path[..2];
            rest = path[3..];
        }
        else if (path.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(path, UriKind.Absolute, out var uri))
        {
            prefix = $"{uri.Scheme}://{uri.Host}";
            rest = path[(path.IndexOf(uri.Host, StringComparison.OrdinalIgnoreCase) + uri.Host.Length)..].TrimStart('/');
            separator = '/';
        }
        else if (separator == '/' && path.EndsWith('/') && char.IsLetterOrDigit(path[0]))
        {
            // The address of a browser tab ("code.acme.example/acme/billing/"): every segment is a level, the
            // last one included, so the start page of a repository shares a token with the pages below it.
            var slash = path.IndexOf('/');
            prefix = path[..slash];
            rest = path[(slash + 1)..];
            levels = true;
        }
        else
        {
            yield break;
        }

        var segments = rest.Split(separator, StringSplitOptions.RemoveEmptyEntries);
        var current = prefix;
        // The last segment is the file / the folder itself: only its ancestors become dir: tokens.
        var count = levels ? segments.Length : segments.Length - 1;
        for (var i = 0; i < count && i < MaxDirDepth; i++)
        {
            current = current + separator + segments[i];
            yield return current;
        }
    }
}

using System.Text;

namespace WorkTrace.Core.Signals;

/// <summary>
/// Splits titles, hosts and paths into lower-case tokens for the classifier, the rule miner and the grouper.
/// The signature is a frozen contract; the splitting heuristics may be refined.
/// </summary>
public static class Tokenizer
{
    /// <summary>
    /// Distinct tokens in order of first appearance. Splits on every non-alphanumeric character, on
    /// lower-to-upper case changes and on letter/digit boundaries; additionally keeps each
    /// separator-delimited word whole ("srv-acme-db01" yields "srv-acme-db01", "srv", "acme", "db", "01", "db01").
    /// Tokens shorter than two characters are dropped.
    /// </summary>
    public static IReadOnlyList<string> Tokenize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();

        void Add(string token)
        {
            if (token.Length >= 2 && seen.Add(token))
            {
                result.Add(token);
            }
        }

        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = word.Trim('.', ',', ';', ':', '(', ')', '[', ']', '{', '}', '"', '\'', '<', '>', '|', '/', '\\', '-', '_');
            if (trimmed.Length == 0)
            {
                continue;
            }

            // The whole word (hosts and file names stay recognisable).
            Add(trimmed.ToLowerInvariant());

            // Alphanumeric runs ("db01"), then their case/digit parts ("db", "01").
            var run = new StringBuilder();
            foreach (var ch in trimmed)
            {
                if (char.IsLetterOrDigit(ch))
                {
                    run.Append(ch);
                    continue;
                }

                FlushRun(run, Add);
            }

            FlushRun(run, Add);
        }

        return result;
    }

    private static void FlushRun(StringBuilder run, Action<string> add)
    {
        if (run.Length == 0)
        {
            return;
        }

        var text = run.ToString();
        run.Clear();
        add(text.ToLowerInvariant());

        var part = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (part.Length > 0)
            {
                var prev = text[i - 1];
                var boundary =
                    (char.IsDigit(prev) != char.IsDigit(ch)) ||
                    (char.IsLower(prev) && char.IsUpper(ch));
                if (boundary)
                {
                    add(part.ToString().ToLowerInvariant());
                    part.Clear();
                }
            }

            part.Append(ch);
        }

        if (part.Length > 0 && part.Length != text.Length)
        {
            add(part.ToString().ToLowerInvariant());
        }
    }
}

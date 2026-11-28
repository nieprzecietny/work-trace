namespace WorkTrace.Learning;

/// <summary>Classification of feature tokens into generic (carry no client identity) and the rest.</summary>
internal static class TokenKinds
{
    /// <summary>Field prefixes whose tokens describe the kind of activity, not whom it is for.</summary>
    private static readonly string[] GenericPrefixes = ["src:", "proc:", "ext:", "app:"];

    public static bool HasGenericPrefix(string token)
    {
        foreach (var prefix in GenericPrefixes)
        {
            if (token.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Value part of a generic prefixed token ("proc:mstsc" -> "mstsc"), or null.</summary>
    public static string? GenericValue(string token)
    {
        foreach (var prefix in GenericPrefixes)
        {
            if (token.StartsWith(prefix, StringComparison.Ordinal) && token.Length > prefix.Length)
            {
                return token[prefix.Length..];
            }
        }

        return null;
    }

    public static bool IsNumeric(string token)
    {
        foreach (var ch in token)
        {
            if (!char.IsDigit(ch))
            {
                return false;
            }
        }

        return token.Length > 0;
    }

    /// <summary>
    /// A plain (non-prefixed) word usable as a rule / group key: at least three characters, not a number,
    /// not one of the generic words (process, app and extension names).
    /// </summary>
    public static bool IsKeyWord(string token, ISet<string> genericWords) =>
        token.Length >= 3
        && !token.Contains(':', StringComparison.Ordinal)
        && !IsNumeric(token)
        && !genericWords.Contains(token);

    /// <summary>Process, app and extension values seen in the given features; they never identify a client.</summary>
    public static HashSet<string> GenericWords(IEnumerable<Core.Model.SignalFeatures> features)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in features)
        {
            if (!string.IsNullOrEmpty(f.Process))
            {
                set.Add(f.Process.ToLowerInvariant());
            }

            set.Add(f.Source.ToString().ToLowerInvariant());
            foreach (var token in f.Tokens)
            {
                if (GenericValue(token) is { } value)
                {
                    set.Add(value);
                }
            }
        }

        return set;
    }
}

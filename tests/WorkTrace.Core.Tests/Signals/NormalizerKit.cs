using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;
using WorkTrace.Core.Rules;
using WorkTrace.Core.Signals;

namespace WorkTrace.Core.Tests.Signals;

/// <summary>Synthetic raw signals for normalizer tests. Every client, host and path is invented.</summary>
internal static class NormalizerKit
{
    public const nint Handle = 0x1234;

    public static SignalNormalizer Normalizer { get; } = new(new RuleMatcher());

    public static RawSignal Raw(SignalSource source, string process, string title, params (string Key, string Value)[] attributes) => new()
    {
        Source = source,
        Process = process,
        Title = title,
        WindowHandle = Handle,
        Attributes = attributes.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
    };

    public static NormalizedSignal Normalize(RawSignal raw, PrivacyPolicy? policy = null)
    {
        var result = Normalizer.Normalize(raw, policy ?? PrivacyPolicy.Empty);
        Assert.NotNull(result);
        return result;
    }

    public static NormalizedSignal? TryNormalize(RawSignal raw, PrivacyPolicy? policy = null) =>
        Normalizer.Normalize(raw, policy ?? PrivacyPolicy.Empty);

    public static string? Attr(this NormalizedSignal signal, string key) =>
        signal.Attributes.TryGetValue(key, out var value) ? value : null;

    public static void AssertPlaceholder(NormalizedSignal? signal, SignalSource source)
    {
        Assert.NotNull(signal);
        Assert.Equal(SignalKey.PrivatePlaceholder(source), signal.Identity);
        Assert.Equal(PrivacyClass.Private, signal.Privacy);
        Assert.Empty(signal.Attributes);
        Assert.Equal("(prywatne)", signal.DisplayName);
        Assert.Equal(Handle, signal.WindowHandle);
    }

    /// <summary>Nothing of the given text appears anywhere in the persisted signal.</summary>
    public static void AssertNoTrace(NormalizedSignal signal, string text)
    {
        Assert.DoesNotContain(text, signal.DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(text, signal.Identity.Key, StringComparison.OrdinalIgnoreCase);
        foreach (var value in signal.Attributes.Values)
        {
            Assert.DoesNotContain(text, value, StringComparison.OrdinalIgnoreCase);
        }
    }
}

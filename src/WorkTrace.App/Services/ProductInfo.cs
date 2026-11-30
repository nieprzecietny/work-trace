using System.Reflection;

namespace WorkTrace.App.Services;

/// <summary>
/// Which build of the application this is, read from the application assembly, so that the dashboard and the
/// tray can say it ("O programie") and a problem report can name the exact build.
/// </summary>
/// <param name="Version">The release number ("0.1.4"), or the label of a build made outside the release workflow.</param>
/// <param name="Build">
/// The build number: the run number of the release workflow that made the package. Null for any other build
/// (a developer's build, a package made by hand).
/// </param>
/// <param name="Commit">The first seven characters of the commit the build was made from; null when the build did not know it.</param>
public sealed record ProductInfo(string Version, string? Build, string? Commit)
{
    /// <summary>
    /// Key of the assembly metadata that carries the build number. The App project writes it from the MSBuild
    /// property <c>BuildNumber</c>, which <c>packaging/common.ps1</c> sets in the release workflow.
    /// </summary>
    public const string BuildMetadataKey = "BuildNumber";

    private const int CommitLength = 7;

    /// <summary>The running application.</summary>
    public static ProductInfo Current { get; } = From(typeof(ProductInfo).Assembly);

    /// <summary>"0.1.4 (kompilacja 57)", or "0.1.4 (kompilacja lokalna)" without a build number.</summary>
    public string Summary => $"{Version} ({BuildText})";

    /// <summary>"kompilacja 57" or "kompilacja lokalna".</summary>
    public string BuildText => Build is null ? "kompilacja lokalna" : $"kompilacja {Build}";

    public static ProductInfo From(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var build = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == BuildMetadataKey)?.Value;
        return Parse(informational, build, assembly.GetName().Version);
    }

    /// <summary>
    /// Reads the SDK's informational version, "0.1.4+71e704959708ee85" (version, then the commit after '+').
    /// The MSIX build is numbered with four parts ("0.1.4.0"); the fourth is the Store's and is not shown.
    /// Without an informational version the assembly version stands in.
    /// </summary>
    public static ProductInfo Parse(string? informationalVersion, string? buildNumber, Version? assemblyVersion = null)
    {
        var text = informationalVersion?.Trim() ?? "";
        var plus = text.IndexOf('+');
        var version = (plus < 0 ? text : text[..plus]).Trim();
        var commit = plus < 0 ? "" : text[(plus + 1)..].Trim();

        if (System.Version.TryParse(version, out var parsed) && parsed.Revision == 0)
        {
            version = parsed.ToString(3);
        }

        if (version.Length == 0)
        {
            version = assemblyVersion is { Build: >= 0 } ? assemblyVersion.ToString(3) : assemblyVersion?.ToString() ?? "?";
        }

        var build = buildNumber?.Trim();
        return new ProductInfo(
            version,
            string.IsNullOrEmpty(build) ? null : build,
            IsCommit(commit) ? commit[..Math.Min(CommitLength, commit.Length)].ToLowerInvariant() : null);
    }

    /// <summary>A commit hash, as opposed to other build metadata a version may carry after '+'.</summary>
    private static bool IsCommit(string text) => text.Length >= CommitLength && text.All(char.IsAsciiHexDigit);
}

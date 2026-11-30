using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WorkTrace.App.Services;

/// <summary>Where the project lives. Releases are published there by the release workflow.</summary>
public static class ProductLinks
{
    public const string Repository = "https://github.com/nieprzecietny/work-trace";

    /// <summary>The download page: the latest release with the installer and the portable zip.</summary>
    public const string Downloads = Repository + "/releases/latest";

    /// <summary>Every release page starts with this; a link from the network is shown only when it does.</summary>
    public const string ReleasePagePrefix = Repository + "/releases/";

    /// <summary>GitHub's public API for the latest release; needs no account.</summary>
    public const string LatestReleaseApi = "https://api.github.com/repos/nieprzecietny/work-trace/releases/latest";
}

public enum UpdateStatus
{
    /// <summary>The running version is the latest release.</summary>
    UpToDate,

    /// <summary>A newer release exists.</summary>
    Newer,

    /// <summary>The running build is newer than the latest release (a developer's build).</summary>
    Ahead,

    /// <summary>The check gave no answer; <see cref="UpdateCheck.Reason"/> says why.</summary>
    Unavailable,
}

/// <param name="Latest">Number of the latest release ("0.1.5"); null when the check gave no answer.</param>
/// <param name="DownloadUrl">The page of that release, else the general download page. Always under <see cref="ProductLinks.Repository"/>.</param>
/// <param name="Reason">Polish, for <see cref="UpdateStatus.Unavailable"/>.</param>
public sealed record UpdateCheck(UpdateStatus Status, string? Latest, string DownloadUrl, string? Reason = null);

/// <summary>
/// The update check behind "Sprawdź, czy jest nowsza wersja". It is the only outbound connection the application
/// ever makes (design section 2.1), so it runs only when the user asks for it: never in the background, never in
/// the demo, and not in the Store build, which the Store updates.
/// </summary>
public interface IUpdateChecker
{
    /// <summary>
    /// Asks for the number of the latest release and compares it with the running version. Never throws for a
    /// network or server problem: those come back as <see cref="UpdateStatus.Unavailable"/>.
    /// </summary>
    Task<UpdateCheck> CheckAsync(CancellationToken ct = default);
}

/// <summary>
/// One GET to <see cref="ProductLinks.LatestReleaseApi"/>. The request carries nothing about the user or the
/// data: no cookie, no account, no identifier; the user agent is the product name and version, which GitHub's
/// API requires. Nothing from the answer is trusted beyond a version number and a link under the project's own
/// release pages. Nothing is logged.
/// </summary>
public sealed partial class GitHubUpdateChecker : IUpdateChecker, IDisposable
{
    /// <summary>A release answer is a few kilobytes; anything much larger is not one.</summary>
    internal const int MaxAnswerBytes = 1 << 20;

    private readonly AppMode _mode;
    private readonly IPackageInfo _package;
    private readonly ProductInfo _current;
    private readonly TimeSpan _timeout;
    private readonly Lazy<HttpClient> _http;

    public GitHubUpdateChecker(AppMode mode, IPackageInfo package)
        : this(mode, package, ProductInfo.Current, CreateHandler, TimeSpan.FromSeconds(10))
    {
    }

    internal GitHubUpdateChecker(AppMode mode, IPackageInfo package, ProductInfo current, Func<HttpMessageHandler> handler, TimeSpan timeout)
    {
        _mode = mode;
        _package = package;
        _current = current;
        _timeout = timeout;
        // Created on the first check: until the user asks, the application has nothing that talks to a network.
        _http = new Lazy<HttpClient>(() => new HttpClient(handler(), disposeHandler: true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan });
    }

    public async Task<UpdateCheck> CheckAsync(CancellationToken ct = default)
    {
        if (_mode.IsDemo)
        {
            return Unavailable("Tryb demo nie łączy się z siecią.");
        }

        if (_package.IsPackaged)
        {
            return Unavailable("Wersję ze Sklepu aktualizuje Microsoft Store.");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ProductLinks.LatestReleaseApi);
            if (!request.Headers.UserAgent.TryParseAdd($"WorkTrace/{_current.Version}"))
            {
                request.Headers.UserAgent.TryParseAdd("WorkTrace");
            }

            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var response = await _http.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                return Unavailable(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
                    ? "GitHub chwilowo nie przyjmuje zapytań z tego adresu (limit). Spróbuj później."
                    : $"GitHub odpowiedział błędem {(int)response.StatusCode}.");
            }

            var answer = await ReadLimitedAsync(response.Content, limit.Token);
            return answer is null ? Unavailable("Nie udało się odczytać odpowiedzi GitHuba.") : Compare(answer);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Unavailable($"GitHub nie odpowiedział w ciągu {_timeout.TotalSeconds:0} s.");
        }
        catch (HttpRequestException)
        {
            return Unavailable("Brak połączenia z github.com.");
        }
        catch (IOException)
        {
            return Unavailable("Połączenie z github.com zostało przerwane.");
        }
        catch (JsonException)
        {
            return Unavailable("Nie udało się odczytać odpowiedzi GitHuba.");
        }
    }

    public void Dispose()
    {
        if (_http.IsValueCreated)
        {
            _http.Value.Dispose();
        }
    }

    /// <summary>Compares the release named in GitHub's answer with the running version.</summary>
    internal UpdateCheck Compare(byte[] answer)
    {
        using var json = JsonDocument.Parse(answer);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("tag_name", out var tagName) || tagName.ValueKind != JsonValueKind.String
            || ReleaseTag().Match(tagName.GetString() ?? "") is not { Success: true } tag
            || !Version.TryParse(tag.Groups[1].Value, out var latest))
        {
            return Unavailable("Nie rozpoznano numeru najnowszego wydania.");
        }

        var page = root.TryGetProperty("html_url", out var url) && url.ValueKind == JsonValueKind.String
            && url.GetString() is { } candidate
            && candidate.StartsWith(ProductLinks.ReleasePagePrefix, StringComparison.Ordinal)
            && Uri.TryCreate(candidate, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps
            ? candidate
            : ProductLinks.Downloads;

        var number = latest.ToString(3);
        if (!(VersionCore().Match(_current.Version) is { Success: true } own && Version.TryParse(own.Value, out var current)))
        {
            // A build that cannot say its own number: show what is released.
            return new UpdateCheck(UpdateStatus.Newer, number, page);
        }

        var status = latest.CompareTo(current) switch
        {
            > 0 => UpdateStatus.Newer,
            0 => UpdateStatus.UpToDate,
            _ => UpdateStatus.Ahead,
        };
        return new UpdateCheck(status, number, page);
    }

    private static UpdateCheck Unavailable(string reason) => new(UpdateStatus.Unavailable, null, ProductLinks.Downloads, reason);

    private static async Task<byte[]?> ReadLimitedAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength > MaxAnswerBytes)
        {
            return null;
        }

        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxAnswerBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static HttpMessageHandler CreateHandler() => new SocketsHttpHandler
    {
        // No state between checks: nothing that could tie one check to another.
        UseCookies = false,
        MaxAutomaticRedirections = 3,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        PooledConnectionLifetime = TimeSpan.FromMinutes(1),
    };

    [GeneratedRegex(@"^v?(\d+\.\d+\.\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseTag();

    [GeneratedRegex(@"^\d+\.\d+\.\d+", RegexOptions.CultureInvariant)]
    private static partial Regex VersionCore();
}

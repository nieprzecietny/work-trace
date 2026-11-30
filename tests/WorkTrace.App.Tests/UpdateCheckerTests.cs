using System.Net;
using System.Text;
using WorkTrace.App.Services;

namespace WorkTrace.App.Tests;

/// <summary>
/// "Sprawdź, czy jest nowsza wersja": one request, on demand, that says nothing about the user. No test here
/// touches the network: the answers come from a handler in memory.
/// </summary>
public sealed class UpdateCheckerTests
{
    private static readonly ProductInfo Running = new("0.1.2", "4", "71e7049");

    private sealed class FakePackage(bool packaged) : IPackageInfo
    {
        public bool IsPackaged => packaged;
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return respond(request, cancellationToken);
        }
    }

    private static Handler Answering(HttpStatusCode status, string body) => new((_, _) => Task.FromResult(
        new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));

    private static GitHubUpdateChecker Checker(Handler handler, ProductInfo? running = null, bool demo = false, bool packaged = false, TimeSpan? timeout = null) =>
        new(new AppMode(demo, true), new FakePackage(packaged), running ?? Running, () => handler, timeout ?? TimeSpan.FromSeconds(5));

    private static string Release(string tag, string? page = null) =>
        $$"""{"tag_name":"{{tag}}","html_url":"{{page ?? ProductLinks.ReleasePagePrefix + "tag/" + tag}}","draft":false,"body":"notes"}""";

    [Theory]
    [InlineData("v0.1.3", UpdateStatus.Newer, "0.1.3")]
    [InlineData("v0.2.0", UpdateStatus.Newer, "0.2.0")]
    [InlineData("v0.1.10", UpdateStatus.Newer, "0.1.10")]
    [InlineData("v0.1.2", UpdateStatus.UpToDate, "0.1.2")]
    [InlineData("0.1.2", UpdateStatus.UpToDate, "0.1.2")]
    [InlineData("v0.1.1", UpdateStatus.Ahead, "0.1.1")]
    public async Task The_latest_release_is_compared_with_the_running_version(string tag, UpdateStatus expected, string latest)
    {
        var handler = Answering(HttpStatusCode.OK, Release(tag));
        using var checker = Checker(handler);

        var check = await checker.CheckAsync();

        Assert.Equal(expected, check.Status);
        Assert.Equal(latest, check.Latest);
        Assert.Equal(ProductLinks.ReleasePagePrefix + "tag/" + tag, check.DownloadUrl);
        Assert.Null(check.Reason);
    }

    [Fact]
    public async Task The_request_asks_only_for_the_latest_release_and_carries_nothing_about_the_user()
    {
        var handler = Answering(HttpStatusCode.OK, Release("v0.1.3"));
        using var checker = Checker(handler);

        await checker.CheckAsync();

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(ProductLinks.LatestReleaseApi, request.RequestUri!.ToString());
        Assert.Equal("", request.RequestUri.Query);
        Assert.Null(request.Content);
        Assert.Equal("WorkTrace/0.1.2", request.Headers.UserAgent.ToString());
        Assert.Equal("application/vnd.github+json", request.Headers.Accept.ToString());
        // Nothing else: no account, no cookie, no identifier of the machine or the user.
        Assert.Equal(["Accept", "User-Agent"], request.Headers.Select(header => header.Key).Order());
    }

    [Fact]
    public async Task Nothing_is_requested_before_the_user_asks()
    {
        var created = 0;
        var handler = Answering(HttpStatusCode.OK, Release("v0.1.3"));
        using var checker = new GitHubUpdateChecker(new AppMode(false, true), new FakePackage(false), Running,
            () => { created++; return handler; }, TimeSpan.FromSeconds(5));

        Assert.Equal(0, created);
        Assert.Empty(handler.Requests);

        await checker.CheckAsync();

        Assert.Equal(1, created);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(true, false, "Tryb demo nie łączy się z siecią.")]
    [InlineData(false, true, "Wersję ze Sklepu aktualizuje Microsoft Store.")]
    public async Task The_demo_and_the_store_build_never_connect(bool demo, bool packaged, string reason)
    {
        var handler = Answering(HttpStatusCode.OK, Release("v9.9.9"));
        using var checker = Checker(handler, demo: demo, packaged: packaged);

        var check = await checker.CheckAsync();

        Assert.Equal(UpdateStatus.Unavailable, check.Status);
        Assert.Equal(reason, check.Reason);
        Assert.Equal(ProductLinks.Downloads, check.DownloadUrl);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("https://downloads.evil.example/WorkTrace-Setup.exe")]
    [InlineData("http://github.com/nieprzecietny/work-trace/releases/tag/v0.1.3")]
    [InlineData("https://github.com/someone-else/work-trace/releases/tag/v0.1.3")]
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    public async Task A_link_outside_the_projects_release_pages_is_replaced_by_the_download_page(string page)
    {
        using var checker = Checker(Answering(HttpStatusCode.OK, Release("v0.1.3", page)));

        var check = await checker.CheckAsync();

        Assert.Equal(UpdateStatus.Newer, check.Status);
        Assert.Equal(ProductLinks.Downloads, check.DownloadUrl);
    }

    [Theory]
    [InlineData("""{"tag_name":"nightly","html_url":"x"}""")]
    [InlineData("""{"tag_name":"v1.2","html_url":"x"}""")]
    [InlineData("""{"tag_name":"v1.2.3<script>","html_url":"x"}""")]
    [InlineData("""{"tag_name":123}""")]
    [InlineData("""{"message":"Not Found"}""")]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("")]
    public async Task An_answer_that_is_not_a_release_gives_no_version(string body)
    {
        using var checker = Checker(Answering(HttpStatusCode.OK, body));

        var check = await checker.CheckAsync();

        Assert.Equal(UpdateStatus.Unavailable, check.Status);
        Assert.Null(check.Latest);
        Assert.False(string.IsNullOrWhiteSpace(check.Reason));
        Assert.Equal(ProductLinks.Downloads, check.DownloadUrl);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "limit")]
    [InlineData(HttpStatusCode.TooManyRequests, "limit")]
    [InlineData(HttpStatusCode.NotFound, "404")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    public async Task A_refusal_or_an_error_of_the_server_is_reported_not_thrown(HttpStatusCode status, string expected)
    {
        using var checker = Checker(Answering(status, """{"message":"no"}"""));

        var check = await checker.CheckAsync();

        Assert.Equal(UpdateStatus.Unavailable, check.Status);
        Assert.Contains(expected, check.Reason);
    }

    [Fact]
    public async Task No_connection_and_no_answer_in_time_are_reported_not_thrown()
    {
        using var offline = Checker(new Handler((_, _) => throw new HttpRequestException("no route")));
        using var silent = Checker(new Handler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }), timeout: TimeSpan.FromMilliseconds(100));

        var noConnection = await offline.CheckAsync();
        var noAnswer = await silent.CheckAsync();

        Assert.Equal(UpdateStatus.Unavailable, noConnection.Status);
        Assert.Equal("Brak połączenia z github.com.", noConnection.Reason);
        Assert.Equal(UpdateStatus.Unavailable, noAnswer.Status);
        Assert.Contains("nie odpowiedział", noAnswer.Reason);
    }

    [Fact]
    public async Task The_caller_can_abandon_the_check()
    {
        using var checker = Checker(new Handler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => checker.CheckAsync(cancel.Token));
    }

    [Fact]
    public async Task An_oversized_answer_is_not_read()
    {
        var huge = "{\"tag_name\":\"v9.9.9\",\"body\":\"" + new string('x', GitHubUpdateChecker.MaxAnswerBytes) + "\"}";
        using var checker = Checker(Answering(HttpStatusCode.OK, huge));

        var check = await checker.CheckAsync();

        Assert.Equal(UpdateStatus.Unavailable, check.Status);
        Assert.Null(check.Latest);
    }

    [Fact]
    public async Task A_build_that_cannot_say_its_number_is_shown_what_is_released()
    {
        var handler = Answering(HttpStatusCode.OK, Release("v0.1.3"));
        using var checker = Checker(handler, running: new ProductInfo("?", null, null));

        var check = await checker.CheckAsync();

        Assert.Equal(UpdateStatus.Newer, check.Status);
        Assert.Equal("0.1.3", check.Latest);
        // "?" is not a valid product token: the user agent falls back to the bare name.
        Assert.Equal("WorkTrace", Assert.Single(handler.Requests).Headers.UserAgent.ToString());
    }

    [Fact]
    public void The_links_point_at_the_projects_own_pages()
    {
        Assert.StartsWith("https://github.com/", ProductLinks.Repository);
        Assert.StartsWith(ProductLinks.Repository + "/", ProductLinks.Downloads);
        Assert.StartsWith(ProductLinks.Repository + "/", ProductLinks.ReleasePagePrefix);
        Assert.StartsWith("https://api.github.com/repos/", ProductLinks.LatestReleaseApi);
        Assert.EndsWith(ProductLinks.Repository["https://github.com/".Length..] + "/releases/latest", ProductLinks.LatestReleaseApi);
    }

    /// <summary>
    /// The one test that does connect: it asks GitHub what the application would ask. Category Live, so the
    /// default run and the workflows skip it; run it by hand after changing the checker.
    /// </summary>
    [Fact]
    [Trait("Category", "Live")]
    public async Task The_real_endpoint_names_a_release_of_this_project()
    {
        using var checker = new GitHubUpdateChecker(new AppMode(false, true), new FakePackage(false));

        var check = await checker.CheckAsync();

        Assert.True(check.Status != UpdateStatus.Unavailable, check.Reason);
        Assert.Matches(@"^\d+\.\d+\.\d+$", check.Latest);
        Assert.StartsWith(ProductLinks.ReleasePagePrefix + "tag/v" + check.Latest, check.DownloadUrl);
    }
}

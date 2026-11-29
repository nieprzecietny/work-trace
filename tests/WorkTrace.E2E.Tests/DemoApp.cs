using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Playwright;

namespace WorkTrace.E2E.Tests;

/// <summary>All end-to-end tests share one demo instance and run one after another.</summary>
[CollectionDefinition(Name)]
public sealed class DemoCollection : ICollectionFixture<DemoApp>
{
    public const string Name = "demo";
}

/// <summary>
/// One demo instance of the app plus one headless Edge with a throwaway profile, shared by every test.
/// The app runs with <c>--demo</c> only: synthetic data, temporary storage, no capture.
/// </summary>
public sealed class DemoApp : IAsyncLifetime
{
    private Process? _process;
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public string BaseUrl { get; private set; } = "";

    public string Token { get; } = Guid.NewGuid().ToString("N");

    public static string RepositoryRoot { get; } = FindRepositoryRoot();

    public static string ScreenshotDirectory { get; } = Path.Combine(RepositoryRoot, ".artifacts", "e2e");

    public async Task InitializeAsync()
    {
        var port = FreePort();
        BaseUrl = $"http://127.0.0.1:{port}";

        var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            ? "Release"
            : "Debug";
        var exe = Path.Combine(RepositoryRoot, "src", "WorkTrace.App", "bin", configuration, "net10.0-windows", "WorkTrace.App.exe");
        Assert.True(File.Exists(exe), $"Build the solution first: {exe} is missing.");

        _process = Process.Start(new ProcessStartInfo(exe)
        {
            ArgumentList = { "--demo", "--port", port.ToString(), "--token", Token },
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("The demo app did not start.");

        await WaitUntilListeningAsync(port);

        Directory.CreateDirectory(ScreenshotDirectory);
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "msedge", Headless = true });
    }

    public async Task DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.DisposeAsync();
        }

        _playwright?.Dispose();

        // Only the process this fixture started, by its own handle.
        if (_process is { HasExited: false })
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync();
        }

        _process?.Dispose();
    }

    /// <summary>A fresh browser context (its own, empty cookie jar): not signed in yet.</summary>
    public async Task<IBrowserContext> NewContextAsync()
    {
        var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            Locale = "pl-PL",
            ViewportSize = new ViewportSize { Width = 1440, Height = 1000 },
        });
        context.SetDefaultTimeout(15_000);
        return context;
    }

    /// <summary>A fresh, authenticated browser page (its own cookie jar).</summary>
    public async Task<IPage> NewPageAsync()
    {
        var context = await NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{BaseUrl}/auth?token={Token}");
        await ReadyAsync(page);
        return page;
    }

    /// <summary>Navigates inside the dashboard and waits until the page is interactive.</summary>
    public async Task GotoAsync(IPage page, string path)
    {
        await page.GotoAsync(BaseUrl + path);
        await ReadyAsync(page);
    }

    /// <summary>Waits until the Blazor circuit is connected, so clicks reach the server.</summary>
    public static async Task ReadyAsync(IPage page)
    {
        await page.WaitForLoadStateAsync(LoadState.DOMContentLoaded);
        await page.WaitForFunctionAsync("() => window.Blazor !== undefined");
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await page.WaitForTimeoutAsync(400);
    }

    public static Task ScreenshotAsync(IPage page, string name) =>
        page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(ScreenshotDirectory, name + ".png"), FullPage = true });

    /// <summary>The framework's "unhandled error" bar must never show.</summary>
    public static async Task AssertNoErrorUiAsync(IPage page)
    {
        var error = page.Locator("#blazor-error-ui");
        if (await error.CountAsync() > 0)
        {
            Assert.False(await error.First.IsVisibleAsync(), "The Blazor error bar is visible.");
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task WaitUntilListeningAsync(int port)
    {
        var deadline = DateTime.UtcNow.AddSeconds(40);
        while (DateTime.UtcNow < deadline)
        {
            if (_process!.HasExited)
            {
                throw new InvalidOperationException(
                    $"The demo app exited with code {_process.ExitCode} before listening. Another demo instance may be running.");
            }

            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(200);
            }
        }

        throw new TimeoutException("The demo app did not start listening in time.");
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "WorkTrace.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("WorkTrace.sln was not found above the test directory.");
    }
}

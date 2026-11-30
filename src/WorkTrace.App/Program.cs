using System.Text.Encodings.Web;
using System.Text.Unicode;
using WorkTrace.App.Components;
using WorkTrace.App.Demo;
using WorkTrace.App.Hosting;
using WorkTrace.App.Mcp;
using WorkTrace.App.Reports;
using WorkTrace.App.Runtime;
using WorkTrace.App.Services;
using WorkTrace.App.Tray;
using WorkTrace.Core.Abstractions;

var options = AppOptions.Parse(args);

using var instance = SingleInstance.Acquire(options.Demo, options.Demo ? options.Port : null);
if (!instance.IsFirst)
{
    instance.SignalFirstInstance();
    return;
}

// Command-line arguments are deliberately not passed on: nothing may override the loopback binding.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = [],
    ContentRootPath = AppContext.BaseDirectory,
});

// Lets an unpublished build serve scoped CSS and blazor.web.js outside the Development environment.
// No-op for a published app.
builder.WebHost.UseStaticWebAssets();

// ---------------------------------------------------------------------------------------------------------
// Composition root.
// ---------------------------------------------------------------------------------------------------------
var services = builder.Services;
var endpoint = options.Demo ? new DashboardEndpoint(options.Token, options.Port ?? 0) : new DashboardEndpoint();
using var demo = options.Demo ? new DemoEnvironment() : null;
var paths = demo?.Paths ?? DataPaths.Resolve(options.DataDirectory);

// Logging: the default providers include the Windows Event Log, and framework messages can quote paths or titles.
// The only sink is our own content-free file log, and only for real data.
builder.Logging.ClearProviders();
if (demo is null)
{
    builder.Logging.AddProvider(new SafeFileLoggerProvider(paths.LogFile));
}

if (demo is not null)
{
    // Demo: the real stores on a temporary database with synthetic data, the real engines and refresher.
    // No collectors, no capture loop, nothing in the real data directory or the registry.
    services.AddWorkTraceDemo(demo);
}
else
{
    // Real mode: SQLite in the data directory, collectors, capture loop and background jobs.
    services.AddWorkTraceRealMode(paths);
}

const bool wired = true;
var mode = new AppMode(options.Demo, wired);
services.AddSingleton(mode);
services.AddSingleton(endpoint);
services.AddWorkTraceAppServices();
services.AddWorkTraceMcp();

// Polish UI: emit letters such as "ś" verbatim instead of as numeric character references.
services.AddWebEncoders(o => o.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.All));
services.AddRazorComponents().AddInteractiveServerComponents();
services.AddSingleton<TrayHost>();
services.AddHostedService(sp => sp.GetRequiredService<TrayHost>());

var app = builder.Build();

// Storage first: nothing may read the database before it is migrated and recovered.
await app.Services.GetRequiredService<IStorageInitializer>().InitializeAsync();
if (demo is not null)
{
    await DemoSeeder.SeedAsync(app.Services, app.Services.GetRequiredService<IClock>().UtcNow, TimeZoneInfo.Local);
}
else
{
    await app.Services.GetRequiredService<DatabaseMaintenance>().SeedBuiltinRulesAsync(app.Services.GetRequiredService<IRuleStore>());
}

// Real mode only: the demo never asks a question and never closes anything.
await endpoint.ResolvePortAsync(app.Services.GetService<ISettingsStore>(), demo is null ? new WindowsPortConflictHandler() : null);
if (endpoint.SavedPortConflict is { } portConflict)
{
    // The file log keeps the event name and nothing of the message; the name says what was in the way, never which program.
    app.Logger.LogWarning(new EventId(100, "SavedDashboardPortReplaced:" + portConflict.Block), "The saved dashboard port cannot be listened on; a new one was picked and saved.");
}

app.Urls.Clear();
app.Urls.Add(endpoint.BaseUrl);

await app.Services.GetRequiredService<IAppControl>().InitializeAsync();

instance.ListenForActivation(() => app.Services.GetRequiredService<TrayHost>().OpenDashboard());

// ---------------------------------------------------------------------------------------------------------
// Pipeline. Security first: Host / Origin checks and the auth cookie guard everything, including the hub;
// the MCP endpoint is guarded by its own key and the user's switch instead of the cookie.
// ---------------------------------------------------------------------------------------------------------
app.UseMiddleware<DashboardSecurityMiddleware>();
app.UseExceptionHandler("/Error", createScopeForErrors: true);
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
app.MapReportExports();
app.MapMcp(McpAccess.Path);

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

await app.RunAsync();

// The host is stopped and its singletons are disposed; the demo directory goes with `demo`.
await app.DisposeAsync();

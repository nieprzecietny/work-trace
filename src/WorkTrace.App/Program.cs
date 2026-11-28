using System.Text.Encodings.Web;
using System.Text.Unicode;
using WorkTrace.App.Components;
using WorkTrace.App.Demo;
using WorkTrace.App.Hosting;
using WorkTrace.App.Reports;
using WorkTrace.App.Services;
using WorkTrace.App.Tray;
using WorkTrace.Core.Abstractions;

var options = AppOptions.Parse(args);

using var instance = SingleInstance.Acquire(options.Demo);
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
bool wired;

if (options.Demo)
{
    // Demo: synthetic in-memory data and stand-in engines. No capture, nothing on disk, no registry.
    services.AddWorkTraceDemo();
    wired = true;
}
else
{
    // ===== REAL MODE: register here (integration phase) =====
    // Storage (WorkTrace.Data), normalizer / tracker / capture loop (WorkTrace.Capture.Windows), learning,
    // the real IAllocationEngine / IAllocationSummarizer / IRuleMatcher, IClock, and RegistryAutostart.
    // The capture loop reads IAppControl.IsPausedAt / Status.PrivateMode and listens to IAppControl.Changed.
    // Set `wired = true` once every store interface is registered.
    services.AddSingleton<IAutostart, RegistryAutostart>();
    wired = false;
}

var mode = new AppMode(options.Demo, wired);
services.AddSingleton(mode);
services.AddSingleton(endpoint);
if (wired)
{
    services.AddWorkTraceAppServices();
}

// Polish UI: emit letters such as "ś" verbatim instead of as numeric character references.
services.AddWebEncoders(o => o.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.All));
services.AddRazorComponents().AddInteractiveServerComponents();
services.AddSingleton<TrayHost>();
services.AddHostedService(sp => sp.GetRequiredService<TrayHost>());

var app = builder.Build();

await endpoint.ResolvePortAsync(app.Services.GetService<ISettingsStore>());
app.Urls.Clear();
app.Urls.Add(endpoint.BaseUrl);

if (app.Services.GetService<IAppControl>() is { } control)
{
    await control.InitializeAsync();
}

instance.ListenForActivation(() => app.Services.GetRequiredService<TrayHost>().OpenDashboard());

// ---------------------------------------------------------------------------------------------------------
// Pipeline. Security first: Host / Origin checks and the auth cookie guard everything, including the hub.
// ---------------------------------------------------------------------------------------------------------
app.UseMiddleware<DashboardSecurityMiddleware>();
if (!wired)
{
    app.Run(NotWiredPage.WriteAsync);
}

app.UseExceptionHandler("/Error", createScopeForErrors: true);
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
if (wired)
{
    app.MapReportExports();
}

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

await app.RunAsync();

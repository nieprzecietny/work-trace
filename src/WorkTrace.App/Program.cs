using WorkTrace.App.Components;
using WorkTrace.App.Tray;

var builder = WebApplication.CreateBuilder(args);

// Lets an unpublished build serve scoped CSS and blazor.web.js outside the Development environment.
// No-op for a published app.
builder.WebHost.UseStaticWebAssets();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddHostedService<TrayHost>();

var app = builder.Build();

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

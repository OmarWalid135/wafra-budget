using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Wafra.Core;
using Wafra.UI;
using Wafra.UI.Services;
using Wafra.Web.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<Wafra.UI.Routes>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// Host-specific implementations of the shared ports (browser APIs via wwwroot/js/wafra-web.js).
builder.Services.AddSingleton<WafraWebJs>();
builder.Services.AddSingleton<IWafraStore, LocalStorageWafraStore>();
builder.Services.AddSingleton<IPlatformServices, WebPlatformServices>();
// SPEC v4 B: reminders via the Notification API + service worker (scoped: taps reach this app's AppState).
builder.Services.AddScoped<INotificationService, WebNotificationService>();
// W46: the web ledger shows NO ads and never runs a third-party script (CSP in index.html: scripts from 'self' only).
// "DemoAdPlaceholder": true (local demo only; false in the repo) shows a dashed "Ad" outline, with no network request.
if (string.Equals(builder.Configuration["DemoAdPlaceholder"], "true", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddScoped<IAdHost, DemoAdHost>();

// Shared UI services: WafraService (+ system clock), Loc, ToastService, UiState, AppState.
builder.Services.AddSingleton(HostPrivacyProfile.Web);          // W67: privacy wording = browser storage, no ads
builder.Services.AddScoped<IDeviceDataPurge, WebDeviceDataPurge>(); // W64: Delete all data purges every wafra.* key

builder.Services.AddWafraUI();

await builder.Build().RunAsync();

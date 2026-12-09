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
// Ads: one AdSense banner at the bottom, only when wwwroot/appsettings.json "Ads" has a publisher + slot id (empty in the
// repo = no banner, no script). Ads:DemoPlaceholder=true shows an outlined "Ad" box for local demos.
builder.Services.AddSingleton(WebAdOptions.From(builder.Configuration));
builder.Services.AddScoped<IAdHost, WebAdHost>();

// Shared UI services: WafraService (+ system clock), Loc, ToastService, UiState, AppState.
builder.Services.AddWafraUI();

await builder.Build().RunAsync();

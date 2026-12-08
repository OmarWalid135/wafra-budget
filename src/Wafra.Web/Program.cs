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
// Signed Pro codes: WebCrypto ECDSA P-256 with Core's ProCode.ProductionPublicKeySpki (fails closed on the placeholder).
builder.Services.AddSingleton<IEntitlementVerifier, WebCryptoEntitlementVerifier>();

// Shared UI services: WafraService (+ system clock), Loc, ToastService, UiState, AppState.
builder.Services.AddWafraUI();
// W09: Pro = signed unlock code (code entry on the Pro screen).
builder.Services.AddWafraWebEntitlements();

await builder.Build().RunAsync();

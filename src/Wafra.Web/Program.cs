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

// Shared UI services: WafraService (+ system clock), Loc, ToastService, UiState, AppState.
builder.Services.AddWafraUI();

await builder.Build().RunAsync();

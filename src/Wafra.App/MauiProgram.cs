using Microsoft.Extensions.Logging;
using Wafra.App.Services;
using Wafra.Core;
using Wafra.UI;
using Wafra.UI.Services;

namespace Wafra.App;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
			});

		builder.Services.AddMauiBlazorWebView();

		// Host-specific implementations of the shared ports.
		builder.Services.AddSingleton<IWafraStore, SqliteWafraStore>();
		builder.Services.AddSingleton<IPlatformServices, MauiPlatformServices>();

		// Shared UI services: WafraService (+ system clock), Loc, ToastService, UiState, AppState.
		builder.Services.AddWafraUI();
		// W09: store beta = all features free; no purchase UI, no code entry, no external payment path (store rules).
		builder.Services.AddWafraNativeBetaEntitlements();

#if DEBUG
		builder.Services.AddBlazorWebViewDeveloperTools();
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}

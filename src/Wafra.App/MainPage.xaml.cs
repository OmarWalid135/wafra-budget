using Microsoft.Extensions.DependencyInjection;
using Wafra.UI.Services;

namespace Wafra.App;

public partial class MainPage : ContentPage
{
	public MainPage()
	{
		InitializeComponent();
		// Notification taps (also on cold start) are delivered to AppState through this WebView.
		var services = IPlatformApplication.Current?.Services;
#if ANDROID || IOS
		// Bottom banner with stable reserved space (W49). Consent sequencing (UMP, then ATT on iOS) is owned by
		// MauiAdsPrivacy and driven by app activation (MauiProgram lifecycle events).
		services?.GetService<Wafra.App.Services.AdBannerController>()?.Attach(adSlot, adHost, adLabel);
#endif
		var router = services?.GetService<Wafra.App.Services.NotificationTapRouter>();
		router?.Attach(blazorWebView);
		// Construct the notification service now so its tap handler is subscribed before AppState asks for it.
		_ = services?.GetService<INotificationService>();
		// W34: finish an FCM withdrawal that failed or was interrupted earlier (no-op without Firebase).
		_ = services?.GetService<Wafra.App.Services.FcmBridge>()?.RetryPendingCleanupAsync();
#if ANDROID || IOS
		// Cold start from a reminder tap: the plugin records it during launch.
		var launch = Plugin.LocalNotification.LocalNotificationCenter.LaunchNotificationDetails;
		if (launch?.DidNotificationLaunchApp == true && router is not null)
		{
			var (link, undoTxId) = Wafra.App.Services.MauiNotificationService.SplitReturningData(launch.Request?.ReturningData);
			if (launch.ActionId == Wafra.App.Services.MauiNotificationService.UndoActionId && undoTxId is not null) router.DeliverUndo(undoTxId);
			else router.Deliver(link);
		}
#endif
	}

	/// <summary>
	/// Runs AppState.ResumeAsync inside the BlazorWebView's renderer dispatcher, so components re-render
	/// safely. (The web build gets the same call from the document's visibilitychange event.)
	/// </summary>
	public async void OnAppResumed()
	{
		try
		{
			await blazorWebView.TryDispatchAsync(sp => _ = sp.GetRequiredService<AppState>().ResumeAsync());
		}
		catch
		{
			// Never crash on resume; AppState reports its own errors via toasts.
		}
	}
}

using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;
using Wafra.App.Services;
#if ANDROID || IOS
using Plugin.AdMob;
using Plugin.LocalNotification;
using Plugin.LocalNotification.Core.Models.AndroidOption;
#endif
#if WAFRA_FCM
using Plugin.Firebase.CloudMessaging;
#endif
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

#if ANDROID || IOS
		// SPEC v4 B layer 1: on-device reminders. Android channels are created here (user-visible in system settings).
		builder.UseLocalNotification(config => config.AddCategory(MauiNotificationService.CreateUndoCategory()).AddAndroid(android =>
		{
			android.AddChannel(new AndroidNotificationChannelRequest
			{
				Id = MauiNotificationService.RemindersChannelId,
				Name = "Reminders / التذكيرات",
				Description = "Bills, debts, budgets, goals and the daily nudge",
				Importance = AndroidImportance.Default,
			});
			android.AddChannel(new AndroidNotificationChannelRequest
			{
				Id = MauiNotificationService.AnnouncementsChannelId,
				Name = "Announcements / إعلانات",
				Description = "News about Wafra (no personal data)",
				Importance = AndroidImportance.Low,
			});
			android.AddChannel(new AndroidNotificationChannelRequest
			{
				Id = MauiNotificationService.CapturesChannelId,
				Name = "Bank SMS / رسائل البنك",
				Description = "A bank SMS was captured: confirm or categorize it",
				Importance = AndroidImportance.High,
			});
		}));
#endif
		ConfigureFirebase(builder);
		ConfigureDeepLinks(builder);

#if ANDROID || IOS
		// Ads (free app): one AdMob banner (MainPage). No ad is requested before Google UMP allows it (consent check ON).
		// W48: MauiAdsPrivacy is the single owner of the consent sequence (UMP on activation, then ATT on iOS), so the
		// plugin's automatic consent request is off. NEVER pass app/financial data to the ads SDK.
		builder.UseAdMob(automaticallyAskForConsent: false, disableConsentCheck: false);
		builder.Services.AddSingleton<AdBannerController>();
		builder.Services.AddSingleton<MauiAdsPrivacy>();
		builder.Services.AddSingleton<IAdsPrivacy>(sp => sp.GetRequiredService<MauiAdsPrivacy>());
		builder.ConfigureLifecycleEvents(events =>
		{
			static void Activated() => IPlatformApplication.Current?.Services.GetService<MauiAdsPrivacy>()?.OnAppActivated();
#if ANDROID
			events.AddAndroid(android => android.OnResume(_ => Activated()));
#else
			events.AddiOS(ios => ios.OnActivated(_ => Activated()).SceneOnActivated(_ => Activated()));
#endif
		});
#endif

		builder.Services.AddMauiBlazorWebView();

		// Host-specific implementations of the shared ports.
		builder.Services.AddSingleton<IWafraStore, SqliteWafraStore>();
		builder.Services.AddSingleton<IPlatformServices, MauiPlatformServices>();
		// Live household sync (end-to-end encrypted, Firestore REST). Hidden while SyncConfig has no Firebase project.
		builder.Services.AddSingleton(SyncConfig.Options);
		builder.Services.AddSingleton<Wafra.UI.Services.Sync.ISyncLocalStore, MauiSyncLocalStore>();
		builder.Services.AddSingleton<Wafra.UI.Services.Sync.IHouseholdCloud>(sp => new FirestoreHouseholdCloud(
			new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, sp.GetRequiredService<Wafra.UI.Services.Sync.HouseholdSyncOptions>(),
			sp.GetRequiredService<Wafra.UI.Services.Sync.ISyncLocalStore>()));
		builder.Services.AddScoped<Wafra.UI.Services.Sync.HouseholdSyncService>(); // one per UI scope, like AppState
		builder.Services.AddSingleton<NotificationTapRouter>();
		builder.Services.AddSingleton<FcmBridge>();
#if ANDROID || IOS
		builder.Services.AddSingleton<Wafra.UI.Services.INotificationService, MauiNotificationService>();
#endif
#if WAFRA_SMS
		// SPEC v4 C: Android SMS_RECEIVED capture (direct-APK flavour). Without WAFRA_SMS, UI's NoOp is used and only
		// the share target ("Share → Wafra") and paste remain.
		builder.Services.AddSingleton<ISmsCaptureService, Wafra.App.Platforms.Android.Sms.AndroidSmsCaptureService>();
#endif

		// W67: what this build does, for the privacy wording (ads/reminders/backup per platform, FCM only if compiled in).
#if ANDROID || IOS
		builder.Services.AddSingleton(HostPrivacyProfile.Phone(pushAnnouncements: FcmBridge.IsEnabled));
#else
		builder.Services.AddSingleton(HostPrivacyProfile.Desktop);
#endif
		// W64: Delete all data purges every Wafra-controlled copy on the device.
		builder.Services.AddSingleton<IDeviceDataPurge, MauiDeviceDataPurge>();

		// Shared UI services: WafraService (+ system clock), Loc, ToastService, UiState, AppState.
		builder.Services.AddWafraUI();

#if DEBUG
		builder.Services.AddBlazorWebViewDeveloperTools();
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}

	/// <summary>
	/// iOS: wafra:// URLs (Apple Shortcuts automation "Open URL wafra://sms?sender=…&amp;text=…", links) go to
	/// AppState.HandleDeepLinkAsync. The URL is passed as-is (percent-encoded UTF-8, Arabic included); AppState decodes it.
	/// Android delivers links through MainActivity (share target) and notification taps.
	/// </summary>
	private static void ConfigureDeepLinks(MauiAppBuilder builder)
	{
#if IOS
		builder.ConfigureLifecycleEvents(events => events.AddiOS(ios => ios.OpenUrl((app, url, _) =>
		{
			var link = url?.AbsoluteString;
			if (link is null || !link.StartsWith("wafra:", StringComparison.OrdinalIgnoreCase)) return false;
			IPlatformApplication.Current?.Services.GetService<NotificationTapRouter>()?.Deliver(link);
			return true;
		})));
#else
		_ = builder;
#endif
	}

	/// <summary>FCM (layer 2) starts only in builds made with the Firebase config file (WAFRA_FCM).</summary>
	private static void ConfigureFirebase(MauiAppBuilder builder)
	{
#if WAFRA_FCM
		builder.ConfigureLifecycleEvents(events =>
		{
#if ANDROID
			events.AddAndroid(android => android.OnCreate((activity, _) =>
			{
				Plugin.Firebase.Core.Platforms.Android.CrossFirebase.Initialize(activity, () => Platform.CurrentActivity!);
				FirebaseCloudMessagingImplementation.ChannelId = MauiNotificationService.AnnouncementsChannelId;
				FirebaseCloudMessagingImplementation.OnNewIntent(activity.Intent);
			}).OnNewIntent((_, intent) => FirebaseCloudMessagingImplementation.OnNewIntent(intent)));
#elif IOS
			events.AddiOS(ios => ios.WillFinishLaunching((_, _) =>
			{
				Plugin.Firebase.Core.Platforms.iOS.CrossFirebase.Initialize();
				FirebaseCloudMessagingImplementation.Initialize();
				return false;
			}));
#endif
		});
#else
		_ = builder;
#endif
	}
}

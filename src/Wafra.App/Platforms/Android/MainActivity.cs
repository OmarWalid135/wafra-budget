using Android.App;
using Android.Content.PM;
using Android.OS;

namespace Wafra.App;

// Portrait only (calculator-style keypad UX). Orientation stays in ConfigurationChanges so a
// rotation request from the system never recreates the activity (and the WebView state).
[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ScreenOrientation = ScreenOrientation.Portrait,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
// wafra://join?k=… household invites (opened from the web join page). Other wafra:// links arrive via notifications.
[IntentFilter([Android.Content.Intent.ActionView],
    Categories = [Android.Content.Intent.CategoryDefault, Android.Content.Intent.CategoryBrowsable],
    DataScheme = "wafra", DataHost = "join")]
public class MainActivity : MauiAppCompatActivity
{
	/// <summary>Intent extra with user-shared SMS text (set by <see cref="ShareToWafraActivity"/>).</summary>
	public const string SharedTextExtra = "wafra_shared_text";

	protected override void OnCreate(Bundle? savedInstanceState)
	{
		base.OnCreate(savedInstanceState);
		// A recreated activity (rotation is blocked, but process death / restore) gets the original intent again:
		// only a fresh launch delivers shared text, so the same share never becomes two captures.
		if (savedInstanceState is null) DeliverLink(Intent);
	}

	protected override void OnNewIntent(Android.Content.Intent? intent)
	{
		base.OnNewIntent(intent);
		DeliverLink(intent);
	}

	private static void DeliverLink(Android.Content.Intent? intent)
	{
		if (intent?.Action == Android.Content.Intent.ActionView && intent.DataString is { } url
			&& url.StartsWith("wafra:", StringComparison.OrdinalIgnoreCase)
			&& !intent.Flags.HasFlag(Android.Content.ActivityFlags.LaunchedFromHistory))
		{
			intent.SetData(null); // never re-deliver on recreation
			IPlatformApplication.Current?.Services.GetService<Wafra.App.Services.NotificationTapRouter>()?.Deliver(url);
			return;
		}
		var text = intent?.GetStringExtra(SharedTextExtra);
		if (string.IsNullOrEmpty(text)) return;
		// Reopened from Recents: Android replays the launch intent; the share was already handled.
		if (intent!.Flags.HasFlag(Android.Content.ActivityFlags.LaunchedFromHistory)) return;
		intent!.RemoveExtra(SharedTextExtra); // never re-deliver on recreation
		IPlatformApplication.Current?.Services.GetService<Wafra.App.Services.NotificationTapRouter>()?.DeliverSharedSms(text);
	}
}

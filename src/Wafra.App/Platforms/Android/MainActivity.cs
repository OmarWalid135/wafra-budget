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
public class MainActivity : MauiAppCompatActivity
{
	/// <summary>Intent extra carrying a wafra:// link (set by <see cref="ShareToWafraActivity"/>).</summary>
	public const string LinkExtra = "wafra_link";

	protected override void OnCreate(Bundle? savedInstanceState)
	{
		base.OnCreate(savedInstanceState);
		DeliverLink(Intent);
	}

	protected override void OnNewIntent(Android.Content.Intent? intent)
	{
		base.OnNewIntent(intent);
		DeliverLink(intent);
	}

	private static void DeliverLink(Android.Content.Intent? intent)
	{
		var link = intent?.GetStringExtra(LinkExtra);
		if (string.IsNullOrEmpty(link)) return;
		intent!.RemoveExtra(LinkExtra); // never re-deliver on recreation
		IPlatformApplication.Current?.Services.GetService<Wafra.App.Services.NotificationTapRouter>()?.Deliver(link);
	}
}

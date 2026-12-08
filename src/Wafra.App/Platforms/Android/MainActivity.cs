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
}

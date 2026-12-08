using Android.App;
using Android.Content;
using Android.OS;

namespace Wafra.App;

/// <summary>
/// SPEC v4 C fallback (works without any SMS permission, so it ships in the Play build too): in the SMS app,
/// long-press a bank message → Share → Wafra. The text travels only in memory (intent extra → MainActivity →
/// <see cref="Services.NotificationTapRouter.DeliverSharedSms"/>) to AppState.IngestSharedSmsAsync with
/// CaptureOrigin.Shared: the allowlist is skipped and the result is always a pending capture the user approves.
/// </summary>
[Activity(Label = "Wafra", Exported = true, NoHistory = true, ExcludeFromRecents = true,
    Theme = "@android:style/Theme.Translucent.NoTitleBar")]
[IntentFilter([Intent.ActionSend], Categories = [Intent.CategoryDefault], DataMimeType = "text/plain")]
public sealed class ShareToWafraActivity : Activity
{
    private const int MaxChars = 2000; // a bank SMS is far shorter; refuses pasting whole documents

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var text = Intent?.GetStringExtra(Intent.ExtraText);
        if (!string.IsNullOrWhiteSpace(text))
        {
            if (text.Length > MaxChars) text = text[..MaxChars];
            var main = new Intent(this, typeof(MainActivity));
            main.PutExtra(MainActivity.SharedTextExtra, text);
            main.AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop | ActivityFlags.SingleTop);
            StartActivity(main);
        }
        Finish();
    }
}

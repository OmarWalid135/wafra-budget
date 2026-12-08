#if WAFRA_SMS
using Android.App;
using Android.Content;
using Android.Provider;
using Wafra.App.Services;
using Wafra.Core;

// RECEIVE_SMS only (no READ_SMS: the inbox is never read or scanned). Present only in WAFRA_SMS builds.
[assembly: UsesPermission("android.permission.RECEIVE_SMS")]

namespace Wafra.App.Platforms.Android.Sms;

/// <summary>
/// SPEC v4 C: receives new SMS (also while the app is closed), keeps only messages from senders the user approved,
/// concatenates multipart messages and hands each one to <see cref="SmsIngestHost"/> (Core parse → pending capture →
/// save → notification). The message text stays in memory: it is never logged or written to disk here.
/// </summary>
[BroadcastReceiver(Name = "com.wafra.app.SmsReceiver", Enabled = true, Exported = true,
    Permission = "android.permission.BROADCAST_SMS")]
[IntentFilter(["android.provider.Telephony.SMS_RECEIVED"])]
public sealed class SmsReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (intent?.Action != Telephony.Sms.Intents.SmsReceivedAction) return;

        var allow = SmsAllowlistCache.Read();
        if (allow.Count == 0) return; // capture off, or nothing approved yet

        var parts = Telephony.Sms.Intents.GetMessagesFromIntent(intent);
        if (parts is null || parts.Length == 0) return;

        // One broadcast carries the parts of a multipart message (and rarely several messages): group by sender.
        var messages = parts
            .Where(p => p is not null && !string.IsNullOrEmpty(p.OriginatingAddress))
            .GroupBy(p => p!.OriginatingAddress!)
            .Select(g => (Sender: g.Key,
                          Body: string.Concat(g.Select(p => p!.MessageBody ?? p.DisplayMessageBody ?? "")),
                          ReceivedAt: DateTimeOffset.FromUnixTimeMilliseconds(g.Min(p => p!.TimestampMillis))))
            .Where(m => m.Body.Length > 0 && allow.Contains(WafraService.NormalizeSender(m.Sender)))
            .ToList();
        if (messages.Count == 0) return;

        // Async work inside the broadcast's ~10 s budget.
        var pending = GoAsync();
        _ = Task.Run(async () =>
        {
            try
            {
                foreach (var m in messages)
                    await SmsIngestHost.ProcessAsync(m.Sender, m.Body, m.ReceivedAt);
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("Wafra", "SMS capture failed: " + ex.GetType().Name); // never the text
            }
            finally
            {
                pending?.Finish();
            }
        });
    }
}
#endif

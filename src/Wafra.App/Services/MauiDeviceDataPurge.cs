using Microsoft.Extensions.Logging;
using Wafra.Core;
using Wafra.UI.Services;

namespace Wafra.App.Services;

/// <summary>
/// W64: what "Delete all data" erases in the MAUI app, before the fresh ledger is written:
/// <list type="number">
/// <item>The SQLite ledger file, its journals and every recovery copy (<see cref="SqliteWafraStore.PurgeAllAsync"/>).</item>
/// <item>Temporary share files (<c>CacheDirectory/share</c>, written for the share sheet by MauiPlatformServices).</item>
/// <item>Android SMS: the sender allowlist cache next to the ledger (rewritten from the fresh ledger on save).</item>
/// <item>Every scheduled and shown local notification (their payloads carry links / transaction ids).</item>
/// <item>FCM (only builds with WAFRA_FCM): unsubscribe and delete the token. Offline, FcmBridge keeps its persisted
/// cleanup flag and finishes on a later start; the purge does not fail for that.</item>
/// </list>
/// Exported/shared files and OS or cloud backups are outside the app's control.
/// </summary>
public sealed class MauiDeviceDataPurge(IWafraStore store, FcmBridge fcm, ILogger<MauiDeviceDataPurge> log) : IDeviceDataPurge
{
    public async Task PurgeAsync()
    {
        if (store is SqliteWafraStore sqlite) await sqlite.PurgeAllAsync(); // throws: nothing else is claimed

        var share = Path.Combine(FileSystem.CacheDirectory, "share");
        if (Directory.Exists(share)) Directory.Delete(share, recursive: true);

        var smsCache = Path.Combine(FileSystem.AppDataDirectory, "sms-allowlist.json");
        if (File.Exists(smsCache)) File.Delete(smsCache);

#if ANDROID || IOS
        try
        {
            Plugin.LocalNotification.LocalNotificationCenter.Current.CancelAll();
            Plugin.LocalNotification.LocalNotificationCenter.Current.ClearAll();
        }
        catch (Exception ex)
        {
            log.LogWarning("Clearing notifications failed: {Type}", ex.GetType().Name);
            throw;
        }
#endif
        // Withdraw FCM (no-op without WAFRA_FCM or if never opted in). Failures stay persisted and are retried by FcmBridge.
        await fcm.SyncTopicAsync(null);
        log.LogInformation("Delete all data: device copies purged.");
    }
}

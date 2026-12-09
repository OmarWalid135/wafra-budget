using Microsoft.Extensions.Logging;
using Wafra.Core;
using Wafra.UI.Services;

namespace Wafra.App.Services;

/// <summary>
/// W64/W71: what "Delete all data" erases in the MAUI app, in the failure-safe order of <see cref="StagedDeviceDataPurge"/>:
/// <list type="number">
/// <item>The "deletion in progress" marker (<c>AppDataDirectory/wafra-purge.pending</c>) is written first.</item>
/// <item>The SQLite ledger file (<see cref="SqliteWafraStore.DeleteLedgerFileAsync"/>): the first destructive step.</item>
/// <item>Cleanup, every step tried even if one fails: the ledger's orphan journals and every recovery copy
/// (<see cref="SqliteWafraStore.DeleteLeftoversAsync"/>); temporary share files (<c>CacheDirectory/share</c>); the Android SMS
/// sender allowlist cache and its <c>.tmp</c> (<see cref="SmsAllowlistFile.Delete"/>, W73); every scheduled and shown local
/// notification (their payloads carry links / record ids); FCM (only builds with WAFRA_FCM: unsubscribe and delete the
/// token; offline, FcmBridge keeps its own persisted cleanup flag and finishes on a later start).</item>
/// <item>The marker is removed. If any cleanup step failed it stays, and the next start finishes the job
/// (<see cref="StagedDeviceDataPurge.ResumePendingAsync"/>, called by AppState before loading the ledger).</item>
/// </list>
/// Exported/shared files and OS or cloud backups are outside the app's control.
/// </summary>
public sealed class MauiDeviceDataPurge(IWafraStore store, FcmBridge fcm, ILogger<MauiDeviceDataPurge> log) : StagedDeviceDataPurge
{
    private static string DataDir => FileSystem.AppDataDirectory;

    protected override Task<string?> ReadMarkerAsync() => Task.FromResult(PurgeMarkerFile.Read(DataDir));

    protected override Task WriteMarkerAsync(string text)
    {
        PurgeMarkerFile.Write(DataDir, text);
        return Task.CompletedTask;
    }

    protected override Task ClearMarkerAsync()
    {
        PurgeMarkerFile.Clear(DataDir);
        return Task.CompletedTask;
    }

    protected override Task DeleteLedgerAsync() =>
        store is SqliteWafraStore sqlite ? sqlite.DeleteLedgerFileAsync() : Task.CompletedTask;

    protected override Task DeleteLedgerUnlessAsync(string keepGeneration) =>
        store is SqliteWafraStore sqlite ? sqlite.DeleteLedgerUnlessGenerationAsync(keepGeneration) : Task.CompletedTask;

    protected override async Task CleanupAsync()
    {
        var failed = new List<string>();
        async Task Step(string name, Func<Task> run)
        {
            try { await run(); }
            catch (Exception ex)
            {
                failed.Add(name);
                log.LogWarning("Delete all data: {Step} failed: {Type}", name, ex.GetType().Name);
            }
        }

        if (store is SqliteWafraStore sqlite) await Step("ledger-leftovers", sqlite.DeleteLeftoversAsync);
        await Step("share-files", () =>
        {
            var share = Path.Combine(FileSystem.CacheDirectory, "share");
            if (Directory.Exists(share)) Directory.Delete(share, recursive: true);
            return Task.CompletedTask;
        });
        await Step("sms-cache", () => { SmsAllowlistFile.Delete(DataDir); return Task.CompletedTask; });
#if ANDROID || IOS
        await Step("notifications", () =>
        {
            Plugin.LocalNotification.LocalNotificationCenter.Current.CancelAll();
            Plugin.LocalNotification.LocalNotificationCenter.Current.ClearAll();
            return Task.CompletedTask;
        });
#endif
        // Withdraw FCM (no-op without WAFRA_FCM or if never opted in). Failures stay persisted and are retried by FcmBridge.
        await Step("fcm", () => fcm.SyncTopicAsync(null));

        if (failed.Count > 0) throw new IOException("Delete all data could not finish: " + string.Join(", ", failed));
        log.LogInformation("Delete all data: device copies purged.");
    }

    protected override void LogFailure(string step, Exception ex) =>
        log.LogWarning("Delete all data step {Step} failed: {Type}", step, ex.GetType().Name);
}

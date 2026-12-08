#if WAFRA_SMS
using Microsoft.Extensions.DependencyInjection;
using Wafra.App.Services;
using Wafra.Core;
using Wafra.UI.Services;

namespace Wafra.App.Platforms.Android.Sms;

/// <summary>
/// Runs Core's SMS ingest for the receiver (CaptureOrigin.Receiver) with exactly one writer per attempt:
/// <list type="number">
/// <item>App UI alive: the live AppState ingests and saves, so its in-memory state stays authoritative.</item>
/// <item>No WebView (app closed): a short-lived AppState on its <b>own</b> <see cref="SqliteWafraStore"/> instance
/// (<see cref="SqliteWafraStore.CreateSibling"/>) loads, ingests and saves. Its revision is tracked separately from the UI
/// store's (W18 compare-and-swap), so a UI that loaded earlier gets a StoreConflictException instead of overwriting the
/// capture. After a confirmed save the UI store raises ExternalChange, so a live AppState reloads.</item>
/// </list>
/// W19: the notification is shown and ExternalChange is raised only when <c>Saved</c> is true. On failure (a revision
/// conflict or an I/O error) there is ONE retry inside the same receiver goAsync window, re-running the idempotent ingest
/// on freshly loaded state (fingerprint de-dup, deterministic tx id <c>tx_&lt;captureId&gt;</c> = <c>tx_cap_&lt;hash&gt;</c> from WafraService.CaptureTxId). The SMS text is
/// held only in memory for that window, never persisted. After that it gives up and logs only the exception type or
/// status.
/// </summary>
internal static class SmsIngestHost
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(400);

    public static async Task ProcessAsync(string sender, string body, DateTimeOffset receivedAtUtc)
    {
        var services = IPlatformApplication.Current?.Services;
        if (services is null) return;

        await Gate.WaitAsync();
        try
        {
            SmsIngestOutcome? outcome = null;
            for (var attempt = 0; attempt < 2 && outcome is not { Saved: true }; attempt++)
            {
                if (attempt > 0) await Task.Delay(RetryDelay); // let the other writer finish, then replay on fresh state
                try
                {
                    outcome = await IngestOnceAsync(services, sender, body, receivedAtUtc);
                }
                catch (Exception ex)
                {
                    global::Android.Util.Log.Warn("Wafra", $"SMS ingest attempt {attempt + 1} failed: {ex.GetType().Name}");
                    outcome = null;
                }
            }

            if (outcome is not { Saved: true })
            {
                global::Android.Util.Log.Warn("Wafra", "SMS capture not saved after retry: " + (outcome?.Status ?? "error"));
                return;
            }
            if (outcome.Notification is { } n && services.GetService<INotificationService>() is MauiNotificationService notifier)
                await notifier.ShowNowAsync(n.Id, n.Title, n.Body, n.DeepLink, MauiNotificationService.CapturesChannelId, n.UndoLink);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<SmsIngestOutcome> IngestOnceAsync(IServiceProvider services, string sender, string body, DateTimeOffset receivedAtUtc)
    {
        var router = services.GetRequiredService<NotificationTapRouter>();
        var (inApp, live) = await router.TryRunInAppAsync(app => app.IngestSmsAsync(sender, body, receivedAtUtc, CaptureOrigin.Receiver));
        if (inApp && live is not null) return live; // the live AppState saved (or reported Saved=false and rolled back)

        // Headless: own store instance (own revision), fresh AppState from a short-lived scope.
        var uiStore = services.GetRequiredService<IWafraStore>() as SqliteWafraStore
            ?? throw new InvalidOperationException("SqliteWafraStore expected");
        var headlessStore = uiStore.CreateSibling(); // not disposed: shares sqlite-net's pooled connection
        await using var scope = services.CreateAsyncScope();
        var app = ActivatorUtilities.CreateInstance<AppState>(scope.ServiceProvider, (IWafraStore)headlessStore);
        try
        {
            var outcome = await app.IngestSmsAsync(sender, body, receivedAtUtc, CaptureOrigin.Receiver);
            if (outcome.Saved && outcome.Status is SmsIngestStatuses.Pending or SmsIngestStatuses.AutoAdded)
                uiStore.RaiseExternalChange(); // a live AppState created meanwhile reloads (its next save would conflict)
            return outcome;
        }
        finally
        {
            (app as IDisposable)?.Dispose();
        }
    }
}
#endif

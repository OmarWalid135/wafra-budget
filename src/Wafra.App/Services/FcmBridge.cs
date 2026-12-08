using Microsoft.Extensions.Logging;
#if WAFRA_FCM
using Plugin.Firebase.CloudMessaging;
#endif

#if !WAFRA_FCM
#pragma warning disable CS9113, CS0169, CS0414 // members are used only in FCM-enabled builds
#endif

namespace Wafra.App.Services;

/// <summary>
/// SPEC v4 B layer 2: Firebase Cloud Messaging. It is compiled in only when the build found the Firebase config file
/// (WAFRA_FCM; see Wafra.App.csproj and docs/NOTIFICATIONS.md). Without that file, every method is a no-op.
/// <list type="bullet">
/// <item><b>W23 consent first:</b> FCM auto-init is OFF in the manifest and Info.plist, so no token exists before opt-in.</item>
/// <item><b>W29/W34 persisted consent state</b> (Preferences, three separate keys):
/// <c>wafra.fcm.consent</c> (opted in), <c>wafra.fcm.cleanup</c> (a withdrawal still has to be completed) and
/// <c>wafra.fcm.topic</c> (last subscribed topic).
/// <list type="number">
/// <item>Opt-in: consent is recorded <i>before</i> auto-init is enabled, so an interrupted first opt-in is still known
/// and gets withdrawn properly later.</item>
/// <item>Withdrawal: the cleanup flag is recorded first. Then auto-init is ALWAYS disabled, the known topics are
/// unsubscribed (best effort), and the token is ALWAYS deleted, even when no topic was recorded. Token-deletion errors
/// (Android and iOS) propagate, so the cleanup flag stays set and <see cref="RetryPendingCleanupAsync"/> repeats it on
/// the next start (and on every reschedule).</item>
/// <item>Reconcile: the first opt-in sync per process unsubscribes every known topic except the wanted one.</item>
/// </list></item>
/// <item><b>Privacy:</b> only the device token and the topic <c>announcements-&lt;lang&gt;</c> reach Firebase. No financial data.</item>
/// </list>
/// </summary>
public sealed class FcmBridge(ILogger<FcmBridge> log, NotificationTapRouter router)
{
    public static bool IsEnabled =>
#if WAFRA_FCM
        true;
#else
        false;
#endif

    private const string TopicKey = "wafra.fcm.topic";
    private const string ConsentKey = "wafra.fcm.consent";
    private const string CleanupKey = "wafra.fcm.cleanup";
    private static readonly string[] KnownTopics = ["announcements-ar", "announcements-en"];

    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _reconciled;
    private bool _hooked;

    /// <summary>lang "ar"/"en" means opted in: (re)subscribe to announcements-&lt;lang&gt;. null means opted out / withdrawn.</summary>
    public async Task SyncTopicAsync(string? lang)
    {
#if WAFRA_FCM
        var wanted = lang is "ar" or "en" ? $"announcements-{lang}" : null;
        await _gate.WaitAsync();
        try
        {
            var prefs = Preferences.Default;
            if (wanted is null)
            {
                await WithdrawIfNeededAsync();
                return;
            }

            if (_reconciled && prefs.Get(ConsentKey, false) && !prefs.Get(CleanupKey, false)
                && prefs.Get<string?>(TopicKey, null) == wanted) return;

            // 1. Record consent BEFORE anything can create a token.
            prefs.Set(ConsentKey, true);
            prefs.Set(CleanupKey, false);
            // 2. Allow the token, validate, subscribe.
            await SetAutoInitAsync(true, deleteToken: false);
            var fcm = CrossFirebaseCloudMessaging.Current;
            await fcm.CheckIfValidAsync(); // throws if Play services / APNs are unavailable
            HookEvents();
            foreach (var t in KnownTopics.Where(t => t != wanted)) await fcm.UnsubscribeFromTopicAsync(t);
            await fcm.SubscribeToTopicAsync(wanted);
            prefs.Set(TopicKey, wanted);
            _reconciled = true;
        }
        catch (Exception ex)
        {
            // State stays as persisted, so the next reschedule or start retries.
            log.LogWarning("FCM sync failed: {Type}", ex.GetType().Name);
        }
        finally
        {
            _gate.Release();
        }
#else
        await Task.CompletedTask;
        _ = lang;
#endif
    }

    /// <summary>Called once at startup: completes a withdrawal that failed or was interrupted earlier.</summary>
    public async Task RetryPendingCleanupAsync()
    {
#if WAFRA_FCM
        if (!Preferences.Default.Get(CleanupKey, false)) return;
        await _gate.WaitAsync();
        try { await WithdrawIfNeededAsync(); }
        catch (Exception ex) { log.LogWarning("FCM cleanup retry failed: {Type}", ex.GetType().Name); }
        finally { _gate.Release(); }
#else
        await Task.CompletedTask;
#endif
    }

#if WAFRA_FCM
    /// <summary>Caller holds _gate. Never-opted-in users (no consent, no cleanup, no topic) are not touched at all.</summary>
    private async Task WithdrawIfNeededAsync()
    {
        var prefs = Preferences.Default;
        var consent = prefs.Get(ConsentKey, false);
        var cleanup = prefs.Get(CleanupKey, false);
        var topic = prefs.Get<string?>(TopicKey, null);
        if (!consent && !cleanup && topic is null) { _reconciled = true; return; }

        prefs.Set(CleanupKey, true);   // persisted first: an interruption is retried on the next start
        prefs.Set(ConsentKey, false);
        await SetAutoInitAsync(false, deleteToken: false); // ALWAYS, before anything that can fail
        var fcm = CrossFirebaseCloudMessaging.Current;
        foreach (var t in KnownTopics)
        {
            try { await fcm.UnsubscribeFromTopicAsync(t); }
            catch (Exception ex) { log.LogWarning("FCM unsubscribe failed: {Type}", ex.GetType().Name); } // the token deletion below ends them anyway
        }
        await SetAutoInitAsync(false, deleteToken: true);  // throws on failure: cleanup flag stays set
        prefs.Remove(TopicKey);
        prefs.Set(CleanupKey, false);
        _reconciled = true;
    }
#endif

#if WAFRA_FCM
    private static async Task SetAutoInitAsync(bool enabled, bool deleteToken)
    {
#if ANDROID
        var messaging = Firebase.Messaging.FirebaseMessaging.Instance;
        messaging.AutoInitEnabled = enabled;
        if (deleteToken) await Android.Gms.Extensions.TasksExtensions.AsAsync(messaging.DeleteToken());
#elif IOS
        var messaging = Firebase.CloudMessaging.Messaging.SharedInstance;
        messaging.AutoInitEnabled = enabled;
        if (deleteToken)
        {
            var tcs = new TaskCompletionSource();
            messaging.DeleteToken(error =>
            {
                // W34: propagate, so the cleanup flag stays set and is retried on the next start.
                if (error is null) tcs.TrySetResult();
                else tcs.TrySetException(new InvalidOperationException("FCM token deletion failed: " + error.Code));
            });
            await tcs.Task;
        }
#else
        await Task.CompletedTask;
#endif
    }

    /// <summary>Foreground messages are shown as a local notification; taps go to the deep link.</summary>
    private void HookEvents()
    {
        if (_hooked) return;
        _hooked = true;
        var fcm = CrossFirebaseCloudMessaging.Current;
        fcm.NotificationTapped += (_, e) => router.Deliver(LinkOf(e.Notification?.Data));
        fcm.Error += (_, e) => log.LogWarning("FCM error");
#if ANDROID
        // Android shows foreground messages through this hook. It uses our own 'announcements' channel.
        FirebaseCloudMessagingImplementation.ShowLocalNotificationAction = n =>
        {
            var svc = IPlatformApplication.Current?.Services.GetService<Wafra.UI.Services.INotificationService>() as MauiNotificationService;
            _ = svc?.ShowAnnouncementAsync(Math.Abs((n.Title + n.Body).GetHashCode()) % 100_000 + 800_000,
                n.Title ?? "Wafra", n.Body ?? "", LinkOf(n.Data));
        };
#endif
    }
#endif

    private static string? LinkOf(IDictionary<string, string>? data) =>
        data is not null && data.TryGetValue("link", out var l) && l.StartsWith("wafra:", StringComparison.OrdinalIgnoreCase) ? l : null;
}

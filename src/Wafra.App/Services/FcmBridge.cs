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
/// <item><b>W23 consent:</b> FCM auto-init is OFF in the manifest and Info.plist, so no token exists before opt-in.
/// <c>AutoInitEnabled</c> is turned on only when the user has opted in (notifications permitted and enabled). On opt-out
/// the app unsubscribes, turns auto-init off and deletes the token.</item>
/// <item><b>W29 reconcile:</b> the last subscribed topic is persisted (Preferences). The first sync after a start
/// unsubscribes from every known topic that is not wanted, so a restart can never leave a stale subscription.</item>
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

    private const string TopicPreferenceKey = "wafra.fcm.topic";
    private static readonly string[] KnownTopics = ["announcements-ar", "announcements-en"];

    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _reconciled;
    private bool _hooked;

    /// <summary>lang "ar"/"en" means opted in: (re)subscribe to announcements-&lt;lang&gt;. null means opted out: unsubscribe.</summary>
    public async Task SyncTopicAsync(string? lang)
    {
#if WAFRA_FCM
        var wanted = lang is "ar" or "en" ? $"announcements-{lang}" : null;
        await _gate.WaitAsync();
        try
        {
            var persisted = Preferences.Default.Get<string?>(TopicPreferenceKey, null);
            if (_reconciled && persisted == wanted) return;

            var fcm = CrossFirebaseCloudMessaging.Current;
            if (wanted is null)
            {
                // Never opted in (no persisted topic): do not touch FCM at all, so no token is created.
                if (persisted is null) { _reconciled = true; return; }
                foreach (var t in KnownTopics) await fcm.UnsubscribeFromTopicAsync(t);
                await SetAutoInitAsync(false, deleteToken: true);
                Preferences.Default.Remove(TopicPreferenceKey);
                _reconciled = true;
                return;
            }

            await SetAutoInitAsync(true, deleteToken: false); // consent given: token creation allowed from now on
            await fcm.CheckIfValidAsync();                     // throws if Play services / APNs are unavailable
            HookEvents();
            foreach (var t in KnownTopics.Where(t => t != wanted)) await fcm.UnsubscribeFromTopicAsync(t);
            await fcm.SubscribeToTopicAsync(wanted);
            Preferences.Default.Set(TopicPreferenceKey, wanted);
            _reconciled = true;
        }
        catch (Exception ex)
        {
            // Persisted value unchanged, so the next reschedule retries.
            log.LogWarning("FCM topic sync failed: {Type}", ex.GetType().Name);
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
            messaging.DeleteToken(error => tcs.TrySetResult()); // best effort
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

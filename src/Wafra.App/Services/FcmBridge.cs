using Microsoft.Extensions.Logging;
#if WAFRA_FCM
using Plugin.Firebase.CloudMessaging;
#endif

#if !WAFRA_FCM
#pragma warning disable CS9113, CS0169 // members are used only in FCM-enabled builds
#endif

namespace Wafra.App.Services;

/// <summary>
/// SPEC v4 B layer 2: Firebase Cloud Messaging, compiled in only when the build found the Firebase config file
/// (WAFRA_FCM, see Wafra.App.csproj and docs/NOTIFICATIONS.md). Without it every method is a no-op.
/// Privacy: the only thing registered with Firebase is the device token + the topic <c>announcements-&lt;lang&gt;</c>,
/// and only after the user opted in. No financial data is ever sent.
/// </summary>
public sealed class FcmBridge(ILogger<FcmBridge> log, NotificationTapRouter router)
{
    public static bool IsEnabled =>
#if WAFRA_FCM
        true;
#else
        false;
#endif

    private string? _subscribedTopic;
    private bool _hooked;

    /// <summary>lang = "ar"/"en" to (re)subscribe to announcements-&lt;lang&gt;; null to unsubscribe (opt-out).</summary>
    public async Task SyncTopicAsync(string? lang)
    {
#if WAFRA_FCM
        var wanted = lang is "ar" or "en" ? $"announcements-{lang}" : null;
        if (wanted == _subscribedTopic) return;
        try
        {
            var fcm = CrossFirebaseCloudMessaging.Current;
            if (wanted is not null)
            {
                await fcm.CheckIfValidAsync(); // throws if Play services / APNs registration are unavailable
                HookEvents();
            }
            if (_subscribedTopic is not null) await fcm.UnsubscribeFromTopicAsync(_subscribedTopic);
            if (wanted is not null) await fcm.SubscribeToTopicAsync(wanted);
            _subscribedTopic = wanted;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "FCM topic sync failed (announcements stay off until the next reschedule)");
        }
#else
        await Task.CompletedTask;
        _ = lang;
#endif
    }

    /// <summary>Foreground messages → local notification; taps → deep link.</summary>
    private void HookEvents()
    {
#if WAFRA_FCM
        if (_hooked) return;
        _hooked = true;
        var fcm = CrossFirebaseCloudMessaging.Current;
        fcm.NotificationTapped += (_, e) => router.Deliver(LinkOf(e.Notification?.Data));
        fcm.Error += (_, e) => log.LogWarning("FCM error: {Message}", e.Message);
#if ANDROID
        // Android shows foreground messages through this hook; use our own 'announcements' channel.
        FirebaseCloudMessagingImplementation.ShowLocalNotificationAction = n =>
        {
            var svc = IPlatformApplication.Current?.Services.GetService<Wafra.UI.Services.INotificationService>() as MauiNotificationService;
            _ = svc?.ShowAnnouncementAsync(Math.Abs((n.Title + n.Body).GetHashCode()) % 100_000 + 800_000,
                n.Title ?? "Wafra", n.Body ?? "", LinkOf(n.Data));
        };
#endif
#endif
    }

    private static string? LinkOf(IDictionary<string, string>? data) =>
        data is not null && data.TryGetValue("link", out var l) && l.StartsWith("wafra:", StringComparison.OrdinalIgnoreCase) ? l : null;
}

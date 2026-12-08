#if ANDROID || IOS
using Microsoft.Extensions.Logging;
using Plugin.LocalNotification;
using Plugin.LocalNotification.Core.Models;
using Plugin.LocalNotification.Core.Models.AndroidOption;
using Wafra.Core;
using Wafra.UI.Services;
using LocalCenter = Plugin.LocalNotification.LocalNotificationCenter;

namespace Wafra.App.Services;

/// <summary>
/// SPEC v4 B, layer 1 (+ layer 2 hook): on-device reminders with Plugin.LocalNotification.
/// <list type="bullet">
/// <item><b>RescheduleAsync</b>: cancels every pending reminder, then schedules the plan (Core already limits it to the
/// next 14 days / 60 items). Inexact scheduling: no exact-alarm permission is requested or declared.</item>
/// <item><b>Permission</b>: Android 13+ POST_NOTIFICATIONS runtime prompt / iOS UNUserNotificationCenter prompt.
/// Only called from the setup wizard step 8 or Settings, never at launch.</item>
/// <item><b>Tap</b>: the item's deep link (ReturningData) goes to <see cref="NotificationTapRouter"/> →
/// AppState.HandleDeepLinkAsync.</item>
/// <item><b>FCM</b> (only when built with WAFRA_FCM): subscribes to <c>announcements-&lt;lang&gt;</c> after opt-in,
/// see <see cref="FcmBridge"/>.</item>
/// </list>
/// </summary>
public sealed class MauiNotificationService : Wafra.UI.Services.INotificationService
{
    public const string RemindersChannelId = "reminders";
    public const string AnnouncementsChannelId = "announcements";
    public const string CapturesChannelId = "captures";
    private const int TestNotificationId = 900_001;

    private readonly ILogger<MauiNotificationService> _log;
    private readonly FcmBridge _fcm;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MauiNotificationService(ILogger<MauiNotificationService> log, NotificationTapRouter router, FcmBridge fcm)
    {
        _log = log;
        _fcm = fcm;
        LocalCenter.Current.NotificationActionTapped += e =>
        {
            var (link, undoTxId) = SplitReturningData(e.Request?.ReturningData);
            if (e.ActionId == UndoActionId)
            {
                // Our own action button on our own auto-added capture notification: undo directly (no link confirm).
                if (undoTxId is not null) router.DeliverUndo(undoTxId);
                LocalCenter.Current.Clear(e.Request!.NotificationId);
            }
            else if (e.IsTapped) router.Deliver(link);
        };
    }

    /// <summary>Action id of the "Undo" button (category <see cref="UndoCategory"/>, registered in MauiProgram).</summary>
    public const int UndoActionId = 7101;
    public const NotificationCategoryType UndoCategory = NotificationCategoryType.Status;
    private const string UndoLinkPrefix = "wafra://undo-capture/";

    /// <summary>The "Undo" button shown on an auto-added SMS capture notification.</summary>
    public static NotificationCategory CreateUndoCategory() => new(UndoCategory)
    {
        ActionList =
        [
            new NotificationAction(UndoActionId)
            {
                Title = "تراجع · Undo",
                Android = { LaunchAppWhenTapped = true },
                Apple = { Action = Plugin.LocalNotification.Core.Models.AppleOption.AppleActionType.Foreground },
            },
        ],
    };

    // ReturningData = "<deep link>" or "<deep link>\n<undo link>" (both wafra:// links, no personal data).
    internal static (string? Link, string? UndoTxId) SplitReturningData(string? data)
    {
        if (string.IsNullOrEmpty(data)) return (null, null);
        var nl = data.IndexOf('\n');
        if (nl < 0) return (data, null);
        var undo = data[(nl + 1)..];
        return (data[..nl], undo.StartsWith(UndoLinkPrefix, StringComparison.Ordinal) && undo.Length > UndoLinkPrefix.Length
            ? Uri.UnescapeDataString(undo[UndoLinkPrefix.Length..]) : null);
    }

    public async Task<bool> IsPermittedAsync()
    {
        try { return await LocalCenter.Current.AreNotificationsEnabled(); }
        catch (Exception ex) { _log.LogWarning(ex, "AreNotificationsEnabled failed"); return false; }
    }

    public async Task<bool> RequestPermissionAsync()
    {
        try
        {
            if (await LocalCenter.Current.AreNotificationsEnabled()) return true;
            var request = new NotificationPermission();
            request.Android.RequestPermissionToScheduleExactAlarm = false; // inexact is fine (SPEC v4 B)
            return await MainThread.InvokeOnMainThreadAsync(() => LocalCenter.Current.RequestNotificationPermission(request));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "RequestNotificationPermission failed");
            return false;
        }
    }

    public async Task RescheduleAsync(NotificationPlan plan, Func<NotificationItem, (string Title, string Body)> render, string lang)
    {
        await _gate.WaitAsync();
        try
        {
            await CancelPendingAsync();

            var permitted = await IsPermittedAsync();
            var items = plan?.Items ?? [];
            if (permitted)
            {
                var now = DateTime.Now;
                foreach (var item in items)
                {
                    if (item.FireAt <= now) continue;
                    var (title, body) = render(item);
                    await LocalCenter.Current.Show(new NotificationRequest
                    {
                        NotificationId = item.Id,
                        Title = title,
                        Description = body,
                        ReturningData = item.DeepLink, // only the deep link; the text is already rendered
                        Schedule = new NotificationRequestSchedule
                        {
                            NotifyTime = item.FireAt,
                            Android = new AndroidScheduleOptions { ScheduleMode = AndroidScheduleMode.InexactAllowWhileIdle },
                        },
                        Android = new AndroidOptions { ChannelId = RemindersChannelId, AutoCancel = true },
                    });
                }
            }

            // Layer 2 (binding contract): opted in = OS permission granted AND notifications enabled in Wafra, which Core
            // signals with a non-empty plan (Settings → Notifications off yields an empty plan). Anything else withdraws:
            // unsubscribe, auto-init off, token deleted (FcmBridge, W23/W29/W34).
            var optedIn = permitted && items.Count > 0 && !string.IsNullOrEmpty(lang);
            await _fcm.SyncTopicAsync(optedIn ? lang : null);
        }
        catch (Exception ex)
        {
            // Reminders are best-effort: never break a save/resume because the OS refused a schedule.
            _log.LogWarning(ex, "RescheduleAsync failed");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SendTestAsync(string title, string body)
    {
        try
        {
            if (!await IsPermittedAsync() && !await RequestPermissionAsync()) return;
            await LocalCenter.Current.Show(new NotificationRequest
            {
                NotificationId = TestNotificationId,
                Title = title,
                Description = body,
                ReturningData = "wafra://settings/notifications",
                Android = new AndroidOptions { ChannelId = RemindersChannelId, AutoCancel = true },
            });
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SendTestAsync failed");
        }
    }

    /// <summary>Shows a remote (FCM) message received while the app is in the foreground.</summary>
    internal Task ShowAnnouncementAsync(int id, string title, string body, string? link) =>
        ShowNowAsync(id, title, body, link ?? "wafra://home", AnnouncementsChannelId);

    /// <summary>Shows a notification immediately (bank SMS capture result, FCM foreground message).</summary>
    internal async Task ShowNowAsync(int id, string title, string body, string link, string channelId, string? undoLink = null)
    {
        try
        {
            var request = new NotificationRequest
            {
                NotificationId = id,
                Title = title,
                Description = body,
                ReturningData = undoLink is null ? link : link + "\n" + undoLink,
                Android = new AndroidOptions { ChannelId = channelId, AutoCancel = true },
            };
            if (undoLink is not null) request.CategoryType = UndoCategory;
            await LocalCenter.Current.Show(request);
        }
        catch (Exception ex)
        {
            _log.LogWarning("Show notification failed: {Type}", ex.GetType().Name);
        }
    }

    private static async Task CancelPendingAsync()
    {
        // Cancel only what is still scheduled; notifications already in the tray stay visible.
        var pending = await LocalCenter.Current.GetPendingNotificationList();
        var ids = pending?.Select(p => p.NotificationId).Where(id => id != TestNotificationId).ToArray() ?? [];
        if (ids.Length > 0) LocalCenter.Current.Cancel(ids);
    }
}
#endif

using Wafra.Core;

namespace Wafra.UI.Services;

/// <summary>
/// On-device reminders (BINDING host contract, v4). Hosts: MAUI = local notifications (+ FCM topics), web = Notification API
/// + service worker. AppState calls <see cref="RescheduleAsync"/> (debounced) after every successful save and on resume, with
/// <paramref name="render"/> turning an item into text in <paramref name="lang"/>. Master toggle off → an EMPTY plan
/// (the host cancels everything and unsubscribes from FCM topics). A tap on a notification → host calls
/// <see cref="AppState.HandleDeepLinkAsync"/> with the item's DeepLink.
/// </summary>
public interface INotificationService
{
    Task<bool> RequestPermissionAsync();
    Task<bool> IsPermittedAsync();
    Task RescheduleAsync(NotificationPlan plan, Func<NotificationItem, (string Title, string Body)> render, string lang);
    Task SendTestAsync(string title, string body);
}

/// <summary>Default when the host registers nothing: no permission, nothing scheduled.</summary>
public sealed class NoOpNotificationService : INotificationService
{
    public Task<bool> RequestPermissionAsync() => Task.FromResult(false);
    public Task<bool> IsPermittedAsync() => Task.FromResult(false);
    public Task RescheduleAsync(NotificationPlan plan, Func<NotificationItem, (string Title, string Body)> render, string lang) => Task.CompletedTask;
    public Task SendTestAsync(string title, string body) => Task.CompletedTask;
}

#if WAFRA_SMS
using Microsoft.Extensions.DependencyInjection;
using Wafra.App.Services;
using Wafra.Core;
using Wafra.UI.Services;

namespace Wafra.App.Platforms.Android.Sms;

/// <summary>
/// Runs Core's SMS ingest with a single writer:
/// <list type="number">
/// <item>App UI alive → the live AppState ingests and saves (its in-memory state stays authoritative).</item>
/// <item>No WebView (app closed) → a short-lived DI scope's AppState loads from the store, ingests and saves, then the
/// store raises ExternalChange so an AppState created meanwhile reloads instead of overwriting.</item>
/// </list>
/// The returned (already localized) notification is shown at once on the "captures" channel.
/// </summary>
internal static class SmsIngestHost
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task ProcessAsync(string sender, string body, DateTimeOffset receivedAt)
    {
        var services = IPlatformApplication.Current?.Services;
        if (services is null) return;

        await Gate.WaitAsync();
        try
        {
            var router = services.GetRequiredService<NotificationTapRouter>();
            var (inApp, shown) = await router.TryRunInAppAsync(app => app.IngestSmsAsync(sender, body, receivedAt, false));
            if (!inApp)
            {
                await using var scope = services.CreateAsyncScope();
                var app = scope.ServiceProvider.GetRequiredService<AppState>();
                shown = await app.IngestSmsAsync(sender, body, receivedAt, false);
                (services.GetService<IWafraStore>() as SqliteWafraStore)?.RaiseExternalChange();
            }

            if (shown is { } n && services.GetService<INotificationService>() is MauiNotificationService notifier)
                await notifier.ShowNowAsync(n.Id, n.Title, n.Body, n.DeepLink, MauiNotificationService.CapturesChannelId);
        }
        finally
        {
            Gate.Release();
        }
    }
}
#endif

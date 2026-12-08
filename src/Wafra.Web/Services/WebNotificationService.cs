using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Wafra.Core;
using Wafra.UI.Services;

namespace Wafra.Web.Services;

/// <summary>
/// SPEC v4 B for the website: browser Notification API, shown through the service worker's
/// <c>showNotification</c> (required on Android Chrome; also used by installed PWAs).
/// <para><b>Honest limits</b> (no server, no web push in v4): reminders due within the next 24 h fire only while a
/// Wafra tab or the installed PWA is open (JS timers, re-armed on every save/resume); on the next open, reminders that
/// came due while it was closed (last 24 h, at most 3) are shown once. iOS shows web notifications only for a
/// Home-Screen PWA (iOS 16.4+). See docs/NOTIFICATIONS.md.</para>
/// <para>Scoped (one per app in WASM) so a tapped notification's deep link reaches the same AppState instance.
/// A cold start from a tap arrives as <c>?link=wafra://…</c>.</para>
/// </summary>
public sealed class WebNotificationService : INotificationService, IDisposable
{
    private readonly WafraWebJs _js;
    private readonly IServiceProvider _services;
    private DotNetObjectReference<WebNotificationService>? _ref;
    private bool _startLinkHandled;

    public WebNotificationService(WafraWebJs js, IServiceProvider services, NavigationManager nav)
    {
        _js = js;
        _services = services;
        // Cold start from a notification tap: the service worker opened ./?link=wafra://…
        var uri = new Uri(nav.Uri);
        var link = QueryValue(uri.Query, "link");
        if (link is not null && !_startLinkHandled)
        {
            _startLinkHandled = true;
            _ = DeliverLaterAsync(link);
        }
    }

    private async Task DeliverLaterAsync(string link)
    {
        await Task.Yield(); // let the constructor (and AppState's, if it is resolving us) finish first
        await DeliverAsync(link);
    }

    public async Task<bool> IsPermittedAsync()
    {
        try { return await (await ModuleAsync()).InvokeAsync<string>("notifPermission") == "granted"; }
        catch (JSException) { return false; }
    }

    public async Task<bool> RequestPermissionAsync()
    {
        try { return await (await ModuleAsync()).InvokeAsync<string>("notifRequest") == "granted"; }
        catch (JSException) { return false; }
    }

    public async Task RescheduleAsync(NotificationPlan plan, Func<NotificationItem, (string Title, string Body)> render, string lang)
    {
        try
        {
            var items = (plan?.Items ?? []).Select(i =>
            {
                var (title, body) = render(i);
                return new JsItem(i.Key, i.FireAt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture), title, body, i.DeepLink);
            }).ToArray();
            await (await ModuleAsync()).InvokeAsync<int>("notifSchedule", (object)items);
        }
        catch (JSException)
        {
            // Best-effort: never break a save/resume because of notifications.
        }
    }

    public async Task SendTestAsync(string title, string body)
    {
        try
        {
            if (!await IsPermittedAsync() && !await RequestPermissionAsync()) return;
            await (await ModuleAsync()).InvokeAsync<bool>("notifTest", title, body);
        }
        catch (JSException) { }
    }

    /// <summary>A notification was tapped while the app is open (forwarded by the service worker).</summary>
    [JSInvokable]
    public Task OnNotificationLink(string link) => DeliverAsync(link);

    private Task DeliverAsync(string link)
    {
        if (string.IsNullOrWhiteSpace(link) || !link.StartsWith("wafra:", StringComparison.OrdinalIgnoreCase)) return Task.CompletedTask;
        // Resolved lazily: AppState may depend on INotificationService (no constructor cycle). AppState queues the link
        // until it is ready/onboarded.
        var app = (AppState?)_services.GetService(typeof(AppState));
        return app?.HandleDeepLinkAsync(link) ?? Task.CompletedTask;
    }

    private async Task<IJSObjectReference> ModuleAsync()
    {
        var module = await _js.ModuleAsync();
        if (_ref is null)
        {
            _ref = DotNetObjectReference.Create(this);
            await module.InvokeVoidAsync("notifInit", _ref);
        }
        return module;
    }

    private static string? QueryValue(string query, string key)
    {
        foreach (var kv in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = kv.IndexOf('=');
            if (i > 0 && string.Equals(kv[..i], key, StringComparison.OrdinalIgnoreCase)) return Uri.UnescapeDataString(kv[(i + 1)..]);
        }
        return null;
    }

    public void Dispose() => _ref?.Dispose();

    // Serialized camelCase by JS interop: { key, fireAt, title, body, link }.
    public sealed record JsItem(string Key, string FireAt, string Title, string Body, string Link);
}

using Microsoft.AspNetCore.Components.WebView.Maui;
using Microsoft.Extensions.DependencyInjection;
using Wafra.UI.Services;

namespace Wafra.App.Services;

/// <summary>
/// Delivers a tapped notification's deep link (<c>wafra://…</c>) to <see cref="AppState.HandleDeepLinkAsync"/>
/// on the BlazorWebView's dispatcher (AppState is scoped to the WebView). On a cold start the tap arrives before the
/// WebView exists: the link is kept and delivered as soon as the page attaches (AppState itself then waits until
/// it is Ready / onboarded).
/// </summary>
public sealed class NotificationTapRouter
{
    private readonly object _gate = new();
    private BlazorWebView? _webView;
    private string? _pending;

    public void Attach(BlazorWebView webView)
    {
        lock (_gate) _webView = webView;
        webView.BlazorWebViewInitialized += (_, _) => _ = FlushAsync();
        _ = FlushAsync();
    }

    public void Deliver(string? link)
    {
        if (string.IsNullOrWhiteSpace(link) || !link.StartsWith("wafra:", StringComparison.OrdinalIgnoreCase)) return;
        lock (_gate) _pending = link;
        _ = FlushAsync();
    }

    /// <summary>
    /// Runs <paramref name="work"/> against the live AppState (the one bound to the visible WebView), so its in-memory
    /// state stays the single writer. Returns ok=false when no WebView is alive (app closed / activity destroyed).
    /// </summary>
    public async Task<(bool Ok, T? Result)> TryRunInAppAsync<T>(Func<AppState, Task<T>> work)
    {
        BlazorWebView? view;
        lock (_gate) view = _webView;
        if (view is null) return (false, default);
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool dispatched;
        try
        {
            dispatched = await MainThread.InvokeOnMainThreadAsync(() => view.TryDispatchAsync(sp =>
            {
                var app = sp.GetRequiredService<AppState>();
                _ = RunAsync();
                async Task RunAsync()
                {
                    try { tcs.TrySetResult(await work(app)); }
                    catch (Exception ex) { tcs.TrySetException(ex); }
                }
            }));
        }
        catch
        {
            dispatched = false;
        }
        if (!dispatched) return (false, default);
        return (true, await tcs.Task);
    }

    private async Task FlushAsync()
    {
        BlazorWebView? view;
        string? link;
        lock (_gate) { view = _webView; link = _pending; }
        if (view is null || link is null) return;

        for (var attempt = 0; attempt < 20; attempt++)
        {
            bool dispatched;
            try
            {
                dispatched = await MainThread.InvokeOnMainThreadAsync(() =>
                    view.TryDispatchAsync(sp => _ = sp.GetRequiredService<AppState>().HandleDeepLinkAsync(link)));
            }
            catch
            {
                dispatched = false;
            }
            if (dispatched)
            {
                lock (_gate) { if (_pending == link) _pending = null; }
                return;
            }
            await Task.Delay(250); // WebView/renderer not ready yet (cold start)
        }
    }
}

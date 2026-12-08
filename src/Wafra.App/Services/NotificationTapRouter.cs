using Microsoft.AspNetCore.Components.WebView.Maui;
using Microsoft.Extensions.DependencyInjection;
using Wafra.Core;
using Wafra.UI.Services;

namespace Wafra.App.Services;

/// <summary>
/// Hands host events to the live <see cref="AppState"/>. AppState is scoped to the BlazorWebView, so every call runs on the
/// WebView's dispatcher. Covered events: notification taps, wafra:// links, Android "Share → Wafra" text, and the
/// notification "Undo" action. On a cold start the event arrives before the WebView exists. It is kept in memory only and
/// delivered as soon as the page attaches and AppState can take it.
/// </summary>
public sealed class NotificationTapRouter
{
    private const int MaxAttempts = 240;  // × 250 ms = 60 s for the first-run UI to come up
    private readonly object _gate = new();
    private readonly List<Func<AppState, bool>> _pending = [];
    private BlazorWebView? _webView;
    private bool _flushing;
    private readonly HashSet<string> _undone = new(StringComparer.Ordinal);

    public void Attach(BlazorWebView webView)
    {
        lock (_gate) _webView = webView;
        webView.BlazorWebViewInitialized += (_, _) => _ = FlushAsync();
        _ = FlushAsync();
    }

    /// <summary>A wafra:// link (notification tap, iOS URL). AppState queues it itself until it is ready/onboarded.</summary>
    public void Deliver(string? link)
    {
        if (string.IsNullOrWhiteSpace(link) || !link.StartsWith("wafra:", StringComparison.OrdinalIgnoreCase)) return;
        Enqueue(app => { _ = app.HandleDeepLinkAsync(link); return true; });
    }

    /// <summary>Android share target: user-shared SMS text (<see cref="CaptureOrigin.Shared"/>, never auto-posted).
    /// The text is kept only in this in-memory queue until the ready AppState takes it.</summary>
    public void DeliverSharedSms(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        Enqueue(app =>
        {
            if (!app.Ready || app.RecoveryError is not null || !app.State.Settings.Onboarded) return false; // not yet
            _ = app.IngestSharedSmsAsync(null, text, CaptureOrigin.Shared);
            return true;
        });
    }

    /// <summary>"Undo" action of an auto-added capture notification posted by this app (verified by the plugin's
    /// action id on our own notification, so it may undo directly without the link-confirmation step).</summary>
    public void DeliverUndo(string txId)
    {
        if (string.IsNullOrWhiteSpace(txId)) return;
        lock (_gate) { if (!_undone.Add(txId)) return; } // launch details + tap event can both report the same action
        Enqueue(app => { _ = app.UndoCaptureFromNotificationAsync(txId); return true; });
    }

    private void Enqueue(Func<AppState, bool> item)
    {
        lock (_gate) _pending.Add(item);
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
        lock (_gate)
        {
            if (_flushing) return;
            _flushing = true;
        }
        try
        {
            for (var attempt = 0; attempt < MaxAttempts; attempt++)
            {
                BlazorWebView? view;
                Func<AppState, bool>[] items;
                lock (_gate)
                {
                    view = _webView;
                    items = [.. _pending];
                }
                if (view is null || items.Length == 0) return;

                var done = new List<Func<AppState, bool>>();
                bool dispatched;
                try
                {
                    dispatched = await MainThread.InvokeOnMainThreadAsync(() => view.TryDispatchAsync(sp =>
                    {
                        var app = sp.GetRequiredService<AppState>();
                        foreach (var item in items)
                        {
                            try { if (item(app)) done.Add(item); }
                            catch { done.Add(item); } // never retry an item that throws
                        }
                    }));
                }
                catch
                {
                    dispatched = false;
                }
                lock (_gate) foreach (var d in done) _pending.Remove(d);
                if (dispatched && done.Count == items.Length)
                {
                    lock (_gate) { if (_pending.Count == 0) return; } // more arrived meanwhile: go again
                    continue;
                }
                await Task.Delay(250); // WebView/renderer or AppState not ready yet (cold start, setup)
            }
            lock (_gate) _pending.Clear(); // give up after 60 s: nothing stays in memory indefinitely
        }
        finally
        {
            lock (_gate) _flushing = false;
        }
    }
}

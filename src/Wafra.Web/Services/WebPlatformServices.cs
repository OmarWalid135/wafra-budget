using Microsoft.JSInterop;
using Wafra.UI.Services;

namespace Wafra.Web.Services;

/// <summary>
/// Browser implementation of the shared UI's host capabilities (plain web APIs, see wwwroot/js/wafra-web.js):
/// Web Share with a file on phones, otherwise a Blob download; a hidden &lt;input type=file&gt; picker;
/// navigator.vibrate (guarded: unsupported on iOS Safari); window.open for external links.
/// </summary>
public sealed class WebPlatformServices(WafraWebJs js) : IPlatformServices
{
    public async Task ShareFileAsync(string fileName, string content, string mime)
    {
        try
        {
            var module = await js.ModuleAsync();
            await module.InvokeAsync<string>("shareOrDownload", fileName, content, mime);
        }
        catch (JSException)
        {
            // Contract: never throw into the UI.
        }
    }

    public async Task<string?> PickTextFileAsync()
    {
        try
        {
            var module = await js.ModuleAsync();
            // No timeout: the user may take as long as they like in the OS file dialog.
            return await module.InvokeAsync<string?>("pickTextFile", CancellationToken.None, ".json,application/json,text/plain,.txt,.csv");
        }
        catch (JSException)
        {
            return null;
        }
    }

    public void Haptic()
    {
        // Fire-and-forget; must be cheap and never throw. On WebAssembly the in-process runtime allows a sync call.
        if (js.TryGetLoadedModule() is IJSInProcessObjectReference module)
        {
            try { module.InvokeVoid("vibrate", 10); } catch (JSException) { }
        }
        else
        {
            _ = HapticAsync();
        }
    }

    private async Task HapticAsync()
    {
        try
        {
            var module = await js.ModuleAsync();
            await module.InvokeVoidAsync("vibrate", 10);
        }
        catch (JSException) { }
    }

    public async Task OpenUrlAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) return;
        try
        {
            var module = await js.ModuleAsync();
            await module.InvokeVoidAsync("openUrl", uri.AbsoluteUri);
        }
        catch (JSException) { }
    }
}

/// <summary>Lazily imports wwwroot/js/wafra-web.js once and shares it between the web services.</summary>
public sealed class WafraWebJs(IJSRuntime jsRuntime) : IAsyncDisposable
{
    private Task<IJSObjectReference>? _module;
    private IJSObjectReference? _loaded;

    // Relative to <base href>, so it works when hosted under a subpath such as /wafra/.
    public Task<IJSObjectReference> ModuleAsync() => _module ??= ImportAsync();

    public IJSObjectReference? TryGetLoadedModule() => _loaded;

    private async Task<IJSObjectReference> ImportAsync()
    {
        _loaded = await jsRuntime.InvokeAsync<IJSObjectReference>("import", "./js/wafra-web.js");
        return _loaded;
    }

    public async ValueTask DisposeAsync()
    {
        if (_loaded is not null)
        {
            try { await _loaded.DisposeAsync(); } catch (JSDisconnectedException) { }
        }
    }
}

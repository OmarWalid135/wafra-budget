using Microsoft.JSInterop;

namespace Wafra.Web.Services;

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

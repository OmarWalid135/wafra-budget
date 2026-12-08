using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace Wafra.UI.Services;

/// <summary>
/// The one shared import of wwwroot/js/wafra.js per scope. The helpers are optional (hardware keyboard, resume hook, tour
/// spotlight), so callers keep working without them, but an import FAILURE (e.g. a SyntaxError in the module) is never silent:
/// it is logged once per scope to ILogger and Console.Error (browser console on web). Interop that is simply not available yet
/// (prerender) or a closed circuit is not an error and is not logged.
/// </summary>
public sealed class WafraJs(IJSRuntime js, ILogger<WafraJs>? logger = null) : IAsyncDisposable
{
    public const string ModulePath = "./_content/Wafra.UI/js/wafra.js";
    private Task<IJSObjectReference?>? _module;
    private bool _logged;

    /// <summary>The module, or null when JS is unavailable / failed to load (failures logged once).</summary>
    public async Task<IJSObjectReference?> GetAsync()
    {
        var t = _module ??= ImportAsync();
        var m = await t;
        if (m is null && _transient) { _transient = false; if (ReferenceEquals(_module, t)) _module = null; } // retry next time
        return m;
    }

    private bool _transient;

    private async Task<IJSObjectReference?> ImportAsync()
    {
        try { return await js.InvokeAsync<IJSObjectReference>("import", ModulePath); }
        catch (Exception ex) when (ex is InvalidOperationException or JSDisconnectedException or TaskCanceledException)
        {
            _transient = true; // not available yet (prerender) or circuit gone: retry next time, nothing to report
            return null;
        }
        catch (Exception ex)
        {
            Report(ex, "import");
            return null; // cached: the module is broken for this scope
        }
    }

    /// <summary>Logs a JS failure once (import errors, missing exports); later ones go to Debug level only.</summary>
    public void Report(Exception ex, string what)
    {
        if (ex is JSDisconnectedException or TaskCanceledException or ObjectDisposedException) return;
        if (_logged) { logger?.LogDebug(ex, "wafra.js {What} failed", what); return; }
        _logged = true;
        logger?.LogError(ex, "wafra.js {What} failed: keyboard entry, resume hook and tour spotlight are disabled", what);
        try { Console.Error.WriteLine($"[Wafra] wafra.js {what} failed: {ex.GetType().Name}: {ex.Message}"); } catch { /* no console */ }
    }

    public async ValueTask DisposeAsync()
    {
        if (_module is { IsCompletedSuccessfully: true } t && t.Result is { } m)
        {
            try { await m.DisposeAsync(); } catch { /* circuit gone */ }
        }
    }
}

using Microsoft.JSInterop;
using Wafra.Core;

namespace Wafra.Web.Services;

/// <summary>
/// <see cref="IWafraStore"/> on the browser's localStorage (key <c>wafra.net.v1</c>), via JS interop.
/// Stores the same JSON document as the MAUI SQLite store and the backup file (<see cref="WafraJson"/>).
/// localStorage.setItem is atomic per key, so a save is all-or-nothing.
/// The key is deliberately different from the JS prototype's <c>wafra.v1</c> so the two never overwrite each other
/// on the same origin; users move data with Export/Import.
/// </summary>
public sealed class LocalStorageWafraStore(WafraWebJs js) : IWafraStore
{
    public const string StorageKey = "wafra.net.v1";
    private bool _persistRequested;

    public async Task<WafraState?> LoadAsync()
    {
        var module = await js.ModuleAsync();
        var json = await module.InvokeAsync<string?>("storageGet", StorageKey);
        if (string.IsNullOrWhiteSpace(json)) return null; // first run

        // Corrupt data must not come back as null (the next save would overwrite it):
        // throw so AppState shows the recovery screen.
        WafraState? state;
        try
        {
            state = WafraJson.DeserializeState(json);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException("Stored Wafra data could not be read.", ex);
        }
        return state ?? throw new InvalidDataException("Stored Wafra data is empty.");
    }

    public async Task SaveAsync(WafraState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var json = WafraJson.SerializeState(s);
        var module = await js.ModuleAsync();
        var error = await module.InvokeAsync<string>("storageSet", StorageKey, json);
        if (!string.IsNullOrEmpty(error))
            // e.g. QuotaExceededError, or SecurityError in some private modes. AppState keeps the in-memory state
            // and shows a Retry toast.
            throw new IOException($"Saving to browser storage failed: {error}");

        if (!_persistRequested)
        {
            _persistRequested = true;
            // After the first successful save, ask the browser to make storage persistent (no eviction).
            _ = module.InvokeAsync<bool>("persistStorage").AsTask().ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }
}

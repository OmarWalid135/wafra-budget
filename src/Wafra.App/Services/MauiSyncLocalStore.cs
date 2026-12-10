using Wafra.UI.Services.Sync;

namespace Wafra.App.Services;

/// <summary>Household sync secrets (the household key, the anonymous Firebase refresh token) and bookkeeping in the OS
/// secure store (iOS Keychain / Android Keystore-backed). Never in the ledger, so backups and partner files never carry them.</summary>
public sealed class MauiSyncLocalStore : ISyncLocalStore
{
    public async Task<string?> GetAsync(string key)
    {
        try { return await SecureStorage.Default.GetAsync("wafra." + key); }
        catch (Exception) { return null; } // keystore reset (e.g. restored backup on a new phone): behave as not joined
    }

    public async Task SetAsync(string key, string? value)
    {
        if (value is null) SecureStorage.Default.Remove("wafra." + key);
        else await SecureStorage.Default.SetAsync("wafra." + key, value);
    }
}

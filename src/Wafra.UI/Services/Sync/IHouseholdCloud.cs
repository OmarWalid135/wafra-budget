namespace Wafra.UI.Services.Sync;

/// <summary>A device's latest encrypted snapshot in the household: generation (increases on every push) and chunk count.</summary>
public sealed record DeviceHead(string DeviceTag, long Generation, int Chunks);

/// <summary>
/// Storage for encrypted household snapshots. It only ever sees opaque blobs, the household id (a hash of the secret)
/// and device tags. Firestore in the apps (Wafra.App FirestoreHouseholdCloud); an in-memory fake in tests.
/// </summary>
public interface IHouseholdCloud
{
    Task<IReadOnlyList<DeviceHead>> ListAsync(string householdId, CancellationToken ct = default);

    /// <summary>The blob of <paramref name="head"/>, or null when it was replaced meanwhile (read again next round).</summary>
    Task<byte[]?> ReadAsync(string householdId, DeviceHead head, CancellationToken ct = default);

    /// <summary>Atomically publishes <paramref name="blob"/> as generation <paramref name="generation"/> of this device and
    /// removes the chunks of <paramref name="previous"/>.</summary>
    Task WriteAsync(string householdId, string deviceTag, long generation, byte[] blob, DeviceHead? previous, CancellationToken ct = default);

    /// <summary>Removes this device's head and chunks (leaving the household).</summary>
    Task DeleteAsync(string householdId, DeviceHead head, CancellationToken ct = default);
}

/// <summary>Small persistent key-value store for sync secrets and bookkeeping (MAUI SecureStorage in the apps).</summary>
public interface ISyncLocalStore
{
    Task<string?> GetAsync(string key);
    /// <summary>null removes the key.</summary>
    Task SetAsync(string key, string? value);
}

/// <summary>Firebase project the apps sync through. Empty values = sync is not offered in this build.</summary>
public sealed class HouseholdSyncOptions
{
    public string FirebaseProjectId { get; init; } = "";
    /// <summary>Firebase Web API key: a public project identifier (not a secret); access is enforced by security rules.</summary>
    public string FirebaseApiKey { get; init; } = "";
    /// <summary>Where join.html is served (the web app), the web app's origin.</summary>
    public string InviteBaseUrl { get; init; } = "";
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(45);
    public bool IsConfigured => FirebaseProjectId.Length > 0 && FirebaseApiKey.Length > 0 && InviteBaseUrl.Length > 0;
}

/// <summary>A sync failure with a short code (auth, denied, http_NNN, key, version, currency, offline).</summary>
public sealed class HouseholdSyncException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

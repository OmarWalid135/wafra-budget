namespace Wafra.UI.Services;

/// <summary>
/// W64: "Delete all data" must erase EVERY copy Wafra controls on this device, not just overwrite the ledger. Called by
/// <see cref="AppState.ResetAllAsync"/> only after the typed confirmation, BEFORE the fresh ledger is written. A host
/// implementation removes the stored ledger itself (so the next save is a first-run save, revision 0) and every recovery
/// copy, unsaved stash, temporary share file and scheduled notification, and starts the FCM token cleanup when enabled.
/// Files the user exported or shared, and OS / cloud backups, are outside Wafra's control and are not touched.
/// Throws if something could not be removed (AppState then reports err_storage and writes nothing).
/// </summary>
public interface IDeviceDataPurge
{
    Task PurgeAsync();
}

/// <summary>Hosts without a purge (tests, default): Delete all data only overwrites the ledger.</summary>
public sealed class NoOpDeviceDataPurge : IDeviceDataPurge
{
    public bool IsNoOp => true;
    public Task PurgeAsync() => Task.CompletedTask;
}

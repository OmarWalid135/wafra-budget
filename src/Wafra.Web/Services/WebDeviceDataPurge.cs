using System.Diagnostics.CodeAnalysis;
using Microsoft.JSInterop;
using Wafra.Core;
using Wafra.UI.Services;

namespace Wafra.Web.Services;

/// <summary>
/// W64/W71/W72: what "Delete all data" erases in the web ledger, in the failure-safe order of <see cref="StagedDeviceDataPurge"/>:
/// <list type="number">
/// <item>The "deletion in progress" marker (localStorage <c>wafra.purge.pending</c>) is written first.</item>
/// <item>The ledger key <c>wafra.net.v1</c> (first destructive step). Other tabs get a <c>storage</c> event and show a fresh
/// ledger; a tab still holding the old snapshot cannot save it (W70 generation).</item>
/// <item>Cleanup: every other Wafra key (unsaved stash, recovery copies, reminder schedule, lease keys;
/// <see cref="LocalStorageWafraStore.DeleteLeftoversAsync"/>), then the reminders (<c>notifClear</c>: this tab's timers and
/// plain notifications, a BroadcastChannel message so every other open tab drops its timers and plain notifications, and
/// the service worker's shown notifications). A JS failure is reported (not swallowed), so the marker stays and the next
/// start retries.</item>
/// </list>
/// The service-worker cache holds only the app's own files, no data.
/// </summary>
public sealed class WebDeviceDataPurge(IWafraStore store, WafraWebJs js) : StagedDeviceDataPurge
{
    private async Task<IJSObjectReference> ModuleAsync() => await js.ModuleAsync();

    protected override async Task<string?> ReadMarkerAsync()
    {
        var read = await (await ModuleAsync()).InvokeAsync<LocalStorageWafraStore.ReadResult>("storageRead", LocalStorageWafraStore.PurgeMarkerKey);
        return read.Status switch
        {
            "missing" => null,
            "ok" => read.Value ?? "",
            _ => throw new IOException("The purge marker could not be read: " + read.Error),
        };
    }

    protected override async Task WriteMarkerAsync(string text)
    {
        var err = await (await ModuleAsync()).InvokeAsync<string>("storageSet", LocalStorageWafraStore.PurgeMarkerKey, text);
        if (!string.IsNullOrEmpty(err)) throw new IOException("The purge marker could not be written: " + err);
    }

    protected override async Task ClearMarkerAsync()
    {
        var err = await (await ModuleAsync()).InvokeAsync<string>("storageRemove", LocalStorageWafraStore.PurgeMarkerKey);
        if (!string.IsNullOrEmpty(err)) throw new IOException("The purge marker could not be removed: " + err);
    }

    protected override Task DeleteLedgerAsync() =>
        store is LocalStorageWafraStore web ? web.DeleteLedgerAsync() : Task.CompletedTask;

    protected override Task DeleteLedgerUnlessAsync(string keepGeneration) =>
        store is LocalStorageWafraStore web ? web.DeleteLedgerUnlessGenerationAsync(keepGeneration) : Task.CompletedTask;

    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(NotifClearResult))]
    protected override async Task CleanupAsync()
    {
        Exception? storageError = null;
        if (store is LocalStorageWafraStore web)
        {
            try { await web.DeleteLeftoversAsync(); }
            catch (Exception ex) { storageError = ex; } // still clear the reminders below
        }
        var res = await (await ModuleAsync()).InvokeAsync<NotifClearResult?>("notifClear");
        if (res is null || !res.Ok)
            throw new IOException("Reminders could not be fully cleared: " + string.Join(", ", res?.Errors ?? ["no result"]), storageError);
        if (storageError is not null) throw storageError;
    }

    public sealed class NotifClearResult
    {
        public bool Ok { get; set; }
        public string[]? Errors { get; set; }
    }
}

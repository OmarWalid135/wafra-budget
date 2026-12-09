using Microsoft.JSInterop;
using Wafra.Core;
using Wafra.UI.Services;

namespace Wafra.Web.Services;

/// <summary>
/// W64: what "Delete all data" erases in the web ledger before the fresh ledger is written: every Wafra localStorage key
/// (ledger, unsaved stash, recovery copies, reminder schedule, lease keys; <see cref="LocalStorageWafraStore.PurgeAllAsync"/>)
/// and the running reminder timers / shown reminders. The service-worker cache holds only the app's own files, no data.
/// </summary>
public sealed class WebDeviceDataPurge(IWafraStore store, WafraWebJs js) : IDeviceDataPurge
{
    public async Task PurgeAsync()
    {
        if (store is LocalStorageWafraStore web) await web.PurgeAllAsync();
        await (await js.ModuleAsync()).InvokeAsync<bool>("notifClear");
    }
}

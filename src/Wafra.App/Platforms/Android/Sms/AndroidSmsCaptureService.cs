#if WAFRA_SMS
using Wafra.UI.Services;

namespace Wafra.App.Platforms.Android.Sms;

/// <summary>SPEC v4 C: RECEIVE_SMS runtime permission (asked only from the wizard / Settings → Bank SMS).</summary>
public sealed class AndroidSmsCaptureService : ISmsCaptureService
{
    public bool IsSupported => true;

    public async Task<bool> RequestPermissionAsync()
    {
        try
        {
            var status = await MainThread.InvokeOnMainThreadAsync(() => Permissions.RequestAsync<ReceiveSmsPermission>());
            return status == PermissionStatus.Granted;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> IsEnabledAsync()
    {
        try { return await Permissions.CheckStatusAsync<ReceiveSmsPermission>() == PermissionStatus.Granted; }
        catch { return false; }
    }

    private sealed class ReceiveSmsPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            [("android.permission.RECEIVE_SMS", true)];
    }
}
#endif

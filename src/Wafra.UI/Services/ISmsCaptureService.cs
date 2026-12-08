namespace Wafra.UI.Services;

/// <summary>
/// Bank SMS capture host capability (BINDING contract). Android: BroadcastReceiver (RECEIVE_SMS, build flag WAFRA_SMS) calling
/// <see cref="AppState.IngestSmsAsync"/> from a fresh DI scope; iOS: Shortcuts automation → wafra://sms?...; web: not supported
/// ("Paste SMS" works everywhere).
/// </summary>
public interface ISmsCaptureService
{
    /// <summary>The host can read incoming SMS automatically (Android with WAFRA_SMS).</summary>
    bool IsSupported { get; }
    Task<bool> RequestPermissionAsync();
    Task<bool> IsEnabledAsync();
}

/// <summary>Default: automatic SMS reading not available (iOS Shortcuts / paste still work).</summary>
public sealed class NoOpSmsCaptureService : ISmsCaptureService
{
    public bool IsSupported => false;
    public Task<bool> RequestPermissionAsync() => Task.FromResult(false);
    public Task<bool> IsEnabledAsync() => Task.FromResult(false);
}

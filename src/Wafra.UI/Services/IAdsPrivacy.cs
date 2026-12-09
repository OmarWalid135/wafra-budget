namespace Wafra.UI.Services;

/// <summary>Native ads privacy options (Google UMP). Implemented by the MAUI host; no-op elsewhere.</summary>
public interface IAdsPrivacy
{
    bool IsSupported { get; }                       // true on Android/iOS (native ads)
    Task<bool> IsPrivacyOptionsRequiredAsync();     // UMP says an entry point is required (EEA/UK)
    Task ShowPrivacyOptionsAsync();                 // opens the UMP form; returns when dismissed; never throws
}

public sealed class NoOpAdsPrivacy : IAdsPrivacy
{
    public bool IsSupported => false;
    public Task<bool> IsPrivacyOptionsRequiredAsync() => Task.FromResult(false);
    public Task ShowPrivacyOptionsAsync() => Task.CompletedTask;
}

#if ANDROID || IOS
using Microsoft.Extensions.Logging;
using Plugin.AdMob.Services;
using Wafra.UI.Services;

namespace Wafra.App.Services;

/// <summary>
/// Settings → "Privacy &amp; ads" (<see cref="IAdsPrivacy"/>) over Google UMP (Plugin.AdMob's IAdConsentService), plus the
/// consent sequencing:
/// <list type="number">
/// <item>Startup: Plugin.AdMob runs UMP (shows the consent form when required, e.g. EEA/UK). No ad is requested before
/// UMP allows it.</item>
/// <item>iOS: only after UMP has finished, if the App Tracking Transparency status is still "not determined" (no AdMob
/// IDFA message did it already), the ATT prompt is shown (NSUserTrackingUsageDescription, EN + AR). Denial is respected:
/// ads continue without the IDFA and the user is never asked again.</item>
/// </list>
/// Nothing from Wafra's data is passed to the ads SDK (see <see cref="AdBannerController"/>).
/// </summary>
public sealed class MauiAdsPrivacy : IAdsPrivacy
{
    private readonly IAdConsentService _consent;
    private readonly ILogger<MauiAdsPrivacy> _log;
#if IOS
    private int _attAsked;
#endif

    public MauiAdsPrivacy(IAdConsentService consent, ILogger<MauiAdsPrivacy> log)
    {
        _consent = consent;
        _log = log;
        _consent.OnConsentInfoUpdated += (_, _) => AfterConsent();
        _consent.OnConsentFormDismissed += (_, _) => AfterConsent();
    }

    public bool IsSupported => true;

    /// <summary>Called once the UI exists (MainPage): covers a UMP flow that already finished before we subscribed.</summary>
    public void Start() => AfterConsent();

    public Task<bool> IsPrivacyOptionsRequiredAsync()
    {
        try { return Task.FromResult(_consent.IsPrivacyOptionsRequired()); }
        catch (Exception ex) { _log.LogWarning("UMP status failed: {Type}", ex.GetType().Name); return Task.FromResult(false); }
    }

    public async Task ShowPrivacyOptionsAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Dismissed(object? s, EventArgs e) => done.TrySetResult();
        void Failed(object? s, Plugin.AdMob.IConsentError e) => done.TrySetResult();
        _consent.OnConsentFormDismissed += Dismissed;
        _consent.OnConsentFormError += Failed;
        try
        {
            await MainThread.InvokeOnMainThreadAsync(_consent.ShowPrivacyOptionsForm);
            await done.Task.WaitAsync(TimeSpan.FromMinutes(10));
        }
        catch (Exception ex)
        {
            _log.LogWarning("UMP privacy options failed: {Type}", ex.GetType().Name); // never throws to the UI
        }
        finally
        {
            _consent.OnConsentFormDismissed -= Dismissed;
            _consent.OnConsentFormError -= Failed;
        }
    }

    private void AfterConsent()
    {
#if IOS
        try
        {
            if (!_consent.CanRequestAds()) return; // UMP not finished (form showing) or consent missing
            if (AppTrackingTransparency.ATTrackingManager.TrackingAuthorizationStatus !=
                AppTrackingTransparency.ATTrackingManagerAuthorizationStatus.NotDetermined) return;
            if (Interlocked.Exchange(ref _attAsked, 1) == 1) return;
            // ATT must be requested while the app is active; a short delay lets the UMP form finish dismissing.
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                await Task.Delay(500);
                AppTrackingTransparency.ATTrackingManager.RequestTrackingAuthorization(_ => { });
            });
        }
        catch (Exception ex)
        {
            _log.LogWarning("ATT request failed: {Type}", ex.GetType().Name);
        }
#endif
    }
}
#endif

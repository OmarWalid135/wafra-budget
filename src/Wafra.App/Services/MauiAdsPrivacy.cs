#if ANDROID || IOS
using Microsoft.Extensions.Logging;
using Plugin.AdMob.Services;
using Wafra.UI.Services;

namespace Wafra.App.Services;

/// <summary>
/// The single owner of the ads consent sequence, plus Settings → "Privacy &amp; ads" (<see cref="IAdsPrivacy"/>) over
/// Google UMP (Plugin.AdMob's IAdConsentService). Plugin.AdMob's automatic consent request is OFF
/// (<c>UseAdMob(automaticallyAskForConsent: false)</c>); this class runs it, so it knows when the CURRENT session's UMP
/// flow has really finished:
/// <list type="number">
/// <item>On every app activation (<see cref="OnAppActivated"/>, wired in MauiProgram): if this process has not completed
/// UMP yet (or the last attempt failed), it requests consent info and shows the form when required. No ad is requested
/// before UMP allows it (the banner handler checks CanRequestAds).</item>
/// <item>The session counts as complete only on a real outcome of THIS request: consent info updated asynchronously with
/// no form required, or the form dismissed. The plugin's early "info updated" event (raised synchronously when consent
/// stored by an earlier session already allows ads) does NOT count; a failed update or form error lets the next
/// activation retry.</item>
/// <item>iOS (W48): App Tracking Transparency is requested by this class only, and only when the session's UMP flow is
/// complete, ads may be requested, the status is still "not determined" and the app is active. At most one request is in
/// flight. The "asked" flag is set only when the callback returns a determined status; if it is still "not determined"
/// (e.g. the prompt could not be shown because the UMP form was still dismissing or the app was not active), the next
/// activation tries again. A denial is respected: ads continue without the IDFA and the user is never asked again.</item>
/// </list>
/// Nothing from Wafra's data is passed to the ads SDK (see <see cref="AdBannerController"/>).
/// </summary>
public sealed class MauiAdsPrivacy : IAdsPrivacy
{
    private const int Idle = 0, Requesting = 1, Complete = 2;

    private readonly IAdConsentService _consent;
    private readonly ILogger<MauiAdsPrivacy> _log;
    private int _state = Idle;
    private bool _inRequestCall;
#if IOS
    private bool _attDetermined;
    private int _attInFlight;
#endif

    public MauiAdsPrivacy(IAdConsentService consent, ILogger<MauiAdsPrivacy> log)
    {
        _consent = consent;
        _log = log;
        _consent.OnConsentInfoUpdated += (_, _) => OnInfoUpdated();
        _consent.OnConsentFormDismissed += (_, _) => OnFormDismissed();
        _consent.OnConsentInfoFailedToUpdate += (_, e) => OnFailed("update", e?.Message);
        _consent.OnConsentFormError += (_, e) => OnFailed("form", e?.Message);
    }

    public bool IsSupported => true;

    /// <summary>True once this session's UMP flow has finished (see class remarks).</summary>
    public bool IsSessionConsentComplete => Volatile.Read(ref _state) == Complete;

    /// <summary>Raised once, on the main thread, when this session's UMP flow has finished.</summary>
    public event Action? SessionConsentCompleted;

    /// <summary>Raised on the main thread when consent may have changed later in the session (privacy options form).</summary>
    public event Action? ConsentChanged;

    /// <summary>UMP's CanRequestAds (stored consent from an earlier session counts). Never throws.</summary>
    public bool CanRequestAds()
    {
        try { return _consent.CanRequestAds(); }
        catch (Exception ex) { _log.LogWarning("UMP CanRequestAds failed: {Type}", ex.GetType().Name); return false; }
    }

    /// <summary>App became active (Android OnResume, iOS OnActivated). Main thread.</summary>
    public void OnAppActivated()
    {
        if (Interlocked.CompareExchange(ref _state, Requesting, Idle) == Idle)
        {
            _inRequestCall = true;
            try
            {
                _consent.LoadAndShowConsentFormIfRequired();
            }
            catch (Exception ex)
            {
                _log.LogWarning("UMP request failed: {Type}", ex.GetType().Name);
                Volatile.Write(ref _state, Idle); // retry on the next activation
            }
            finally
            {
                _inRequestCall = false;
            }
        }
        TryRequestTracking();
    }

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

    private void OnInfoUpdated()
    {
        if (_inRequestCall) return; // synchronous "stored consent allows ads" event: the request has not finished yet
        if (Volatile.Read(ref _state) == Requesting) MarkComplete();
        else if (Volatile.Read(ref _state) == Complete) MainThread.BeginInvokeOnMainThread(() => ConsentChanged?.Invoke());
    }

    private void OnFormDismissed()
    {
        if (Volatile.Read(ref _state) == Requesting) MarkComplete();
        // When Complete this was the privacy options form; the "info updated" event that follows raises ConsentChanged.
    }

    private void OnFailed(string what, string? message)
    {
        _log.LogInformation("UMP {What} failed: {Message}", what, message);
        // Only the session request is retried; a failing privacy options form leaves the completed session alone.
        Interlocked.CompareExchange(ref _state, Idle, Requesting);
    }

    private void MarkComplete()
    {
        if (Interlocked.CompareExchange(ref _state, Complete, Requesting) != Requesting) return;
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            SessionConsentCompleted?.Invoke();
#if IOS
            await Task.Delay(750); // let the UMP form finish dismissing; if ATT still cannot show, the next activation retries
#else
            await Task.CompletedTask;
#endif
            TryRequestTracking();
        });
    }

    private void TryRequestTracking()
    {
#if IOS
        try
        {
            if (_attDetermined || !IsSessionConsentComplete || !CanRequestAds()) return;
            if (UIKit.UIApplication.SharedApplication.ApplicationState != UIKit.UIApplicationState.Active) return;
            if (AppTrackingTransparency.ATTrackingManager.TrackingAuthorizationStatus !=
                AppTrackingTransparency.ATTrackingManagerAuthorizationStatus.NotDetermined)
            {
                _attDetermined = true; // answered earlier (or by UMP's IDFA message, or restricted): never ask
                return;
            }
            if (Interlocked.Exchange(ref _attInFlight, 1) == 1) return; // one request at a time
            AppTrackingTransparency.ATTrackingManager.RequestTrackingAuthorization(status =>
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (status != AppTrackingTransparency.ATTrackingManagerAuthorizationStatus.NotDetermined)
                        _attDetermined = true;
                    else
                        _log.LogInformation("ATT still not determined; retrying on the next activation.");
                    Volatile.Write(ref _attInFlight, 0);
                }));
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _attInFlight, 0);
            _log.LogWarning("ATT request failed: {Type}", ex.GetType().Name);
        }
#endif
    }
}
#endif

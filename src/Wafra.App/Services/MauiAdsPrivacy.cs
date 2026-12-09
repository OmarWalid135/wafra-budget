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
/// <item>Startup and Settings → "Privacy &amp; ads" are serialized by one gate (<c>_flow</c>): Settings waits for the
/// startup request/form to finish before opening the privacy options form, the startup request does not start while
/// that form is open, and every dismissal / error is attributed to the flow that opened the form, so only startup's own
/// dismissal completes startup (W48, review 8).</item>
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
    // W48 (review 8): which flow owns the consent request / form that is open now. Startup and Settings share the
    // plugin's dismissal events, so every event is attributed to its owner, and only one flow runs at a time.
    private const int NoFlow = 0, StartupFlow = 1, OptionsFlow = 2;

    private readonly IAdConsentService _consent;
    private readonly ILogger<MauiAdsPrivacy> _log;
    private int _state = Idle;
    private int _flow = NoFlow;
    private bool _inRequestCall;
    private TaskCompletionSource _startupSettled = Settled();
    private TaskCompletionSource? _optionsDone;
    private bool _optionsCallerGaveUp;
#if ANDROID
    private WeakReference<Android.App.Activity>? _optionsActivity;
#endif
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
        _consent.OnConsentInfoFailedToUpdate += (_, e) => OnFormOrUpdateFailed("update", e?.Message);
        _consent.OnConsentFormError += (_, e) => OnFormOrUpdateFailed("form", e?.Message);
    }

    public bool IsSupported => true;

    /// <summary>True once this session's UMP flow has finished (see class remarks).</summary>
    public bool IsSessionConsentComplete => Volatile.Read(ref _state) == Complete;

    /// <summary>Raised once, on the main thread, when this session's UMP flow has finished.</summary>
    public event Action? SessionConsentCompleted;

    /// <summary>Raised on the main thread when consent may have changed outside the startup flow (privacy options form).</summary>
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
        ReleaseOrphanedOptionsGate(); // W48 guard: a Settings form that never reported and is provably gone
        // Start (or retry) the session request only when no form of either flow is open.
        if (Volatile.Read(ref _state) == Idle && Interlocked.CompareExchange(ref _flow, StartupFlow, NoFlow) == NoFlow)
        {
            Volatile.Write(ref _startupSettled, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            Volatile.Write(ref _state, Requesting);
            _inRequestCall = true;
            try
            {
                _consent.LoadAndShowConsentFormIfRequired();
            }
            catch (Exception ex)
            {
                _log.LogWarning("UMP request failed: {Type}", ex.GetType().Name);
                EndStartup(complete: false); // retry on the next activation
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

    /// <summary>
    /// Settings → Privacy &amp; ads. Serialized with the startup flow: while the startup consent request/form is in
    /// progress this waits for it to finish (up to 5 min, then returns without opening), and only then opens the
    /// privacy options form, owned by <see cref="OptionsFlow"/>, so its dismissal can never complete startup.
    /// <para>W48 (review 9): the gate stays owned by Settings until the NATIVE form terminates (its own dismissal or
    /// error event), not until this caller stops waiting. The caller may time out (10 min) and return; the gate is then
    /// still held, startup cannot take it, and the late dismissal is still credited to Settings. Only if the plugin never
    /// reports is the gate recovered, by <see cref="ReleaseOrphanedOptionsGate"/> on a later activation, and only when no
    /// form can still be presented.</para>
    /// </summary>
    public async Task ShowPrivacyOptionsAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owned = false;
        try
        {
            for (var attempt = 0; attempt < 3 && !owned; attempt++)
            {
                if (Volatile.Read(ref _flow) == StartupFlow)
                    await Volatile.Read(ref _startupSettled).Task.WaitAsync(TimeSpan.FromMinutes(5));
                owned = Interlocked.CompareExchange(ref _flow, OptionsFlow, NoFlow) == NoFlow;
            }
            if (!owned)
            {
                _log.LogInformation("Privacy options not opened: another consent flow (or a form) is still open.");
                return;
            }
            Volatile.Write(ref _optionsDone, done);
            _optionsCallerGaveUp = false;
            try
            {
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
#if ANDROID
                    _optionsActivity = Platform.CurrentActivity is { } act ? new WeakReference<Android.App.Activity>(act) : null;
#endif
                    _consent.ShowPrivacyOptionsForm();
                });
            }
            catch
            {
                ReleaseOptionsGate(); // the form never opened
                throw;
            }
            try
            {
                await done.Task.WaitAsync(TimeSpan.FromMinutes(10));
            }
            catch (TimeoutException)
            {
                // The caller stops waiting; the form may still be on screen, so the gate stays owned by Settings.
                _optionsCallerGaveUp = true;
                _log.LogInformation("Privacy options: no dismissal after 10 min; Settings keeps the consent gate until the form reports.");
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning("UMP privacy options failed: {Type}", ex.GetType().Name); // never throws to the UI
        }
    }

    /// <summary>Settings' form terminated (dismissed or error): releases the gate. Main thread.</summary>
    private void ReleaseOptionsGate()
    {
        Volatile.Read(ref _optionsDone)?.TrySetResult();
        Volatile.Write(ref _optionsDone, null);
        _optionsCallerGaveUp = false;
#if ANDROID
        _optionsActivity = null;
#endif
        Interlocked.CompareExchange(ref _flow, NoFlow, OptionsFlow);
    }

    /// <summary>
    /// Guard for a plugin that never reports the end of the Settings form: on activation, if Settings still owns the
    /// gate, its caller already gave up waiting, and no form can still be presented, the gate is released. Detection:
    /// iOS: no view controller is presented over the key window's root (the UMP form is a presented view controller);
    /// Android: the activity that showed the form (the UMP form is a dialog inside it) is gone, finishing or no longer
    /// the current one. If it cannot be proven that no form is on screen, the gate stays owned. A process restart
    /// starts with a free gate anyway (in-memory state).
    /// </summary>
    private void ReleaseOrphanedOptionsGate()
    {
        if (Volatile.Read(ref _flow) != OptionsFlow || !_optionsCallerGaveUp) return;
        try
        {
            if (IsConsentFormPossiblyPresented()) return;
            _log.LogInformation("Privacy options form no longer presented and never reported: releasing the consent gate.");
            ReleaseOptionsGate();
        }
        catch (Exception ex)
        {
            _log.LogWarning("Consent gate check failed: {Type}", ex.GetType().Name); // keep the gate
        }
    }

    private bool IsConsentFormPossiblyPresented()
    {
#if IOS
        var root = UIKit.UIApplication.SharedApplication.ConnectedScenes
            .OfType<UIKit.UIWindowScene>()
            .SelectMany(sc => sc.Windows)
            .FirstOrDefault(w => w.IsKeyWindow)?.RootViewController;
        return root?.PresentedViewController is not null;
#elif ANDROID
        if (_optionsActivity is null || !_optionsActivity.TryGetTarget(out var shown)) return false;
        if (shown.IsDestroyed || shown.IsFinishing) return false;
        return ReferenceEquals(shown, Platform.CurrentActivity);
#else
        return true;
#endif
    }

    private void OnInfoUpdated()
    {
        if (_inRequestCall) return; // synchronous "stored consent allows ads" event: the request has not finished yet
        if (Volatile.Read(ref _flow) == StartupFlow)
        {
            if (Volatile.Read(ref _state) == Requesting) EndStartup(complete: true);
            return;
        }
        // Privacy options (or anything else outside startup): consent may have changed.
        MainThread.BeginInvokeOnMainThread(() => ConsentChanged?.Invoke());
    }

    private void OnFormDismissed()
    {
        switch (Volatile.Read(ref _flow))
        {
            case StartupFlow:
                if (Volatile.Read(ref _state) == Requesting) EndStartup(complete: true);
                break;
            case OptionsFlow:
                ReleaseOptionsGate(); // the form's own dismissal; the "info updated" that follows raises ConsentChanged
                break;
        }
    }

    private void OnFormOrUpdateFailed(string what, string? message)
    {
        _log.LogInformation("UMP {What} failed: {Message}", what, message);
        switch (Volatile.Read(ref _flow))
        {
            case StartupFlow:
                if (Volatile.Read(ref _state) == Requesting) EndStartup(complete: false); // retried on the next activation
                break;
            case OptionsFlow:
                ReleaseOptionsGate(); // the form's own error
                break;
        }
    }

    /// <summary>Ends the startup flow: Complete, or back to Idle for a retry. Releases the gate for Settings.</summary>
    private void EndStartup(bool complete)
    {
        if (complete) MarkComplete();
        else Interlocked.CompareExchange(ref _state, Idle, Requesting);
        Interlocked.CompareExchange(ref _flow, NoFlow, StartupFlow);
        Volatile.Read(ref _startupSettled).TrySetResult();
    }

    private static TaskCompletionSource Settled()
    {
        var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        t.SetResult();
        return t;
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

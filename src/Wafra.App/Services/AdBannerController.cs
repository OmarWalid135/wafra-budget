#if ANDROID || IOS
using System.Globalization;
using Microsoft.Extensions.Logging;
using Plugin.AdMob;

namespace Wafra.App.Services;

/// <summary>
/// The single anchored adaptive AdMob banner at the bottom of MainPage.
/// <para><b>PRIVACY RULE: never pass app or financial data to the ad SDK.</b> No keywords, content URL, custom
/// targeting, neighboring content or extras are ever set. The banner gets only its ad unit id. Wafra's budget data stays
/// on the device. Consent: no ad is requested until UMP says ads can be requested (consent check ON; the sequence is
/// owned by <see cref="MauiAdsPrivacy"/>); the SDK then follows the user's choices (TCF/GPP signals, limited /
/// non-personalized ads when personalization was declined).</para>
/// <para><b>Stable space (W49).</b> The slot never grows or shrinks because of fill or no-fill, so the app's tab bar
/// above it never moves under a finger and an ad never appears where a navigation button just was:</para>
/// <list type="bullet">
/// <item>App start, ads eligible (consent stored by an earlier session allows ad requests): the slot is shown in the
/// first layout, with its final height: 1 px separator + 14 dp "Ad" label row + the anchored adaptive banner height,
/// computed up front with the SDK's own anchored-adaptive function for the screen width (the same size the plugin
/// requests; portrait-only app, so it cannot change later).</item>
/// <item>App start, not eligible yet (first run, consent pending): no space. When THIS session's UMP flow completes and
/// allows ads, the slot is shown once, and the first ad request waits <see cref="FirstRequestDelayAfterLateReserve"/>,
/// so the one layout change happens on an empty, labelled area and never puts an ad where a button was.</item>
/// <item>UMP completes without allowing ads: no space all session.</item>
/// <item>Delayed fill: the reserved slot shows the "Ad" label on the neutral background until the ad draws inside it.
/// No fill / error: the same empty reserved slot stays; a new banner is tried after a back-off (1, 2, 4… min, max 15).
/// Neither changes any height.</item>
/// <item>Consent withdrawn mid-session (privacy options), or this session's UMP result disallows ads after the slot was
/// reserved from cached consent (W53): the banner is removed, any scheduled retry / delayed first request is cancelled
/// and nothing more is requested, but the space stays until the next app start, where it is not reserved (the one safe
/// moment to remove it). Eligibility is also re-checked right before every banner creation and retry.</item>
/// </list>
/// </summary>
public sealed class AdBannerController(MauiAdsPrivacy privacy, ILogger<AdBannerController> log)
{
    private const double LabelRowHeight = 14;
    internal static readonly TimeSpan FirstRequestDelayAfterLateReserve = TimeSpan.FromSeconds(2);

    private View? _slot;
    private ContentView? _host;
    private bool _reserved;
    private bool _stopped;
    private int _failures;
    private CancellationTokenSource? _retry;

    public void Attach(View slot, ContentView host, Label label)
    {
        _slot = slot;
        _host = host;
        label.Text = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? "إعلان" : "Ad";
        privacy.ConsentChanged += OnConsentChanged;

        // W53: the session result is always re-checked, also when the slot was reserved from CACHED consent.
        if (!privacy.IsSessionConsentComplete) privacy.SessionConsentCompleted += OnSessionConsentCompleted;

        if (privacy.CanRequestAds())
        {
            Reserve(late: false); // in the first layout: the slot never appears or changes later
        }
    }

    private void OnSessionConsentCompleted()
    {
        privacy.SessionConsentCompleted -= OnSessionConsentCompleted;
        if (!_reserved)
        {
            if (privacy.CanRequestAds()) Reserve(late: true);
        }
        else
        {
            SyncEligibility(); // reserved from cached consent: this session's answer may now disallow ads
        }
    }

    private void Reserve(bool late)
    {
        if (_slot is null || _host is null) return;
        var bannerHeight = AnchoredAdaptiveHeight();
        _host.HeightRequest = bannerHeight;
        _slot.IsVisible = true;
        _reserved = true;
        log.LogInformation("Ad slot reserved: {Height} dp banner + {Label} dp label (+1 px separator).", bannerHeight, LabelRowHeight);
        if (late) ScheduleBanner(FirstRequestDelayAfterLateReserve);
        else CreateBanner();
    }

    private void OnConsentChanged()
    {
        if (!_reserved) return; // never add the slot mid-session; the next app start decides
        SyncEligibility();
    }

    /// <summary>
    /// Applies the current eligibility to a reserved slot. Not eligible: clear the banner and cancel any scheduled
    /// retry / delayed first request, but keep the slot and its height for this session (no layout jump; the next app
    /// start does not reserve it). Eligible again: resume.
    /// </summary>
    private void SyncEligibility()
    {
        if (!privacy.CanRequestAds()) StopAds();
        else if (_stopped)
        {
            _stopped = false;
            _failures = 0;
            CreateBanner();
        }
    }

    private void StopAds()
    {
        _stopped = true;
        _retry?.Cancel();
        if (_host is not null) _host.Content = null; // space stays (no mid-session collapse)
        log.LogInformation("Ads no longer allowed this session: banner cleared, retries cancelled, space kept.");
    }

    private void CreateBanner()
    {
        if (_host is null || _stopped) return;
        // W53: re-checked immediately before every creation (first request, delayed first request, each retry).
        if (!privacy.CanRequestAds()) { StopAds(); return; }
        var banner = new BannerAd
        {
            AdSize = AdSize.SmartBanner, // anchored adaptive: full safe-area width, the height reserved above
            AdUnitId = DeviceInfo.Platform == DevicePlatform.iOS ? AdMobIds.IosBanner : AdMobIds.AndroidBanner,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Start,
        };
        // Fill and no-fill only log / retry: the slot height is NOT touched here (W49).
        banner.OnAdLoaded += (_, _) => MainThread.BeginInvokeOnMainThread(() => _failures = 0);
        banner.OnAdFailedToLoad += (_, e) => MainThread.BeginInvokeOnMainThread(() =>
        {
            log.LogInformation("Ad failed to load: {Message}", e?.Message);
            if (_stopped) return;
            ScheduleBanner(TimeSpan.FromMinutes(Math.Min(15, Math.Pow(2, Math.Min(_failures++, 4)))));
        });
        _host.Content = banner;
    }

    private void ScheduleBanner(TimeSpan delay)
    {
        _retry?.Cancel();
        _retry = new CancellationTokenSource();
        var token = _retry.Token;
        _ = Task.Delay(delay, token).ContinueWith(t =>
        {
            if (!t.IsCanceled) MainThread.BeginInvokeOnMainThread(CreateBanner);
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// The anchored adaptive banner height (dp/pt) for the full screen width, from the ads SDK itself (Google's formula:
    /// a function of the width, at least 50 and at most 15 % of the screen height / 90 on phones). 50 if the SDK call
    /// fails.
    /// </summary>
    private double AnchoredAdaptiveHeight()
    {
        try
        {
            var display = DeviceDisplay.MainDisplayInfo;
            var widthDp = (int)Math.Floor(display.Width / Math.Max(1, display.Density));
#if ANDROID
            var context = Platform.CurrentActivity ?? Platform.AppContext;
            // Deprecated in the SDK binding, but it is exactly what Plugin.AdMob 10.0.130 requests for SmartBanner, so the
            // reserved height matches the ad.
#pragma warning disable CS0618
            var size = Google.Android.Libraries.Ads.Mobile.Sdk.Banner.AdSize
                .GetCurrentOrientationAnchoredAdaptiveBannerAdSize(context, widthDp);
#pragma warning restore CS0618
            var height = size?.Height ?? 0;
#else
            var height = (double)Google.MobileAds.AdSizeCons.GetCurrentOrientationAnchoredAdaptiveBannerAdSize(widthDp).Size.Height;
#endif
            return height >= 50 ? height : 50;
        }
        catch (Exception ex)
        {
            log.LogWarning("Anchored adaptive size failed: {Type}", ex.GetType().Name);
            return 50;
        }
    }
}
#endif

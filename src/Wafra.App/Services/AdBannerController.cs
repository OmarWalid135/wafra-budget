#if ANDROID || IOS
using Microsoft.Extensions.Logging;
using Plugin.AdMob;

namespace Wafra.App.Services;

/// <summary>
/// The single anchored adaptive AdMob banner at the bottom of MainPage.
/// <para><b>PRIVACY RULE: never pass app or financial data to the ad SDK.</b> No keywords, content URL, custom
/// targeting, neighboring content or extras are ever set. The banner gets only its ad unit id. Wafra's budget data stays
/// on the device. Consent: Plugin.AdMob runs Google UMP at startup and requests no ad until UMP says ads can be
/// requested (consent check ON); the SDK then follows the user's choices (TCF/GPP signals, limited/non-personalized ads
/// when personalization was declined).</para>
/// <para>The slot stays 0 high until an ad loads and collapses again on failure. After a failure, a new banner is tried
/// after a back-off (1, 2, 4… min, max 15).</para>
/// </summary>
public sealed class AdBannerController(ILogger<AdBannerController> log)
{
    private ContentView? _slot;
    private ContentView? _host;
    private int _failures;
    private CancellationTokenSource? _retry;

    public void Attach(ContentView slot, ContentView host)
    {
        _slot = slot;
        _host = host;
        CreateBanner();
    }

    private void CreateBanner()
    {
        if (_host is null) return;
        var banner = new BannerAd
        {
            AdSize = AdSize.SmartBanner, // anchored adaptive: full safe-area width, SDK-chosen height
            AdUnitId = DeviceInfo.Platform == DevicePlatform.iOS ? AdMobIds.IosBanner : AdMobIds.AndroidBanner,
        };
        banner.OnAdLoaded += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
        {
            _failures = 0;
            if (_slot is not null) _slot.HeightRequest = -1; // auto: separator + gap + banner
        });
        banner.OnAdFailedToLoad += (_, e) => MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_slot is not null) _slot.HeightRequest = 0; // never an empty bar
            log.LogInformation("Ad failed to load: {Message}", e?.Message);
            ScheduleRetry();
        });
        _host.Content = banner;
    }

    private void ScheduleRetry()
    {
        _retry?.Cancel();
        _retry = new CancellationTokenSource();
        var token = _retry.Token;
        var delay = TimeSpan.FromMinutes(Math.Min(15, Math.Pow(2, Math.Min(_failures++, 4))));
        _ = Task.Delay(delay, token).ContinueWith(t =>
        {
            if (!t.IsCanceled) MainThread.BeginInvokeOnMainThread(CreateBanner);
        }, TaskScheduler.Default);
    }
}
#endif

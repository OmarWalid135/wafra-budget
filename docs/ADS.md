# Ads

Wafra is free and shows **one Google banner** at the bottom of the app on every screen on Android and iOS (AdMob).
The web ledger shows **no ads by design** (W46, see "Web" below).

## The rule: no app or financial data ever goes to an ad SDK

The ad SDKs receive **nothing** from Wafra: no keywords, no content URL, no custom targeting or extras, no screen names,
no amounts, categories, merchants, SMS content or anything from the ledger. The banner request contains only the ad
unit id. This is stated in `AdBannerController.cs`. Any change that passes app data to an ad request must be rejected
in review. Google's SDK itself collects device-level data (advertising ID, IP, device info) under the user's consent
choices. That is disclosed below.

## Android and iOS (AdMob)

### How it works
- **Library:** [Plugin.AdMob](https://github.com/marius-bughiu/Plugin.AdMob) **10.0.130**, pinned.
  - MIT license and open source, with no paid tier.
  - Built for .NET 10 MAUI, on Google's Mobile Ads SDK (Next-Gen on Android, GMA on iOS).
  - Google UMP consent is built in.
  - Rejected alternatives: Plugin.MauiMTAdmob has a proprietary license that forbids modification and decompilation.
    Plugin.AdMob 11.x targets .NET 11.
  - The plugin needs Microsoft.Maui.Controls ≥ 10.0.130, so Wafra.App pins `WafraMauiVersion` 10.0.130 (MAUI
    servicing from NuGet).
- **Layout** (`MainPage.xaml`): a Grid with the BlazorWebView in row `*` and the ad slot in row `Auto` at the very
  bottom, inside the safe area (`SafeAreaEdges="Container"`: above the Android navigation bar and the iOS home
  indicator).
  - The WebView ends above the native ad, so sheets, the keypad and toasts can never sit under or behind it.
  - **Stable space (W49).** The slot never grows or shrinks on fill or no-fill, so the tab bar never moves and an
    ad never appears where a navigation button just was:
    - If consent stored by an earlier session already allows ad requests at app start, the slot is in the first
      layout with its final height: 1 px separator + 14 dp "Ad" / "إعلان" label row (also the gap between the tab bar
      and the ad, AdMob accidental-click guidance) + the anchored adaptive banner height, computed up front with the
      SDK's own anchored-adaptive function for the screen width (the same size the plugin requests; the app is
      portrait-only). Neutral grey background.
    - If ads are not eligible yet (first run, consent pending), there is no space. When this session's UMP flow
      completes and allows ads, the slot appears once, and the first ad request waits 2 s, so that single layout change
      happens on an empty labelled area. If UMP does not allow ads, there is no space all session.
    - Delayed fill shows the empty labelled slot until the ad draws inside it. No fill / errors keep the same slot and
      retry after 1, 2, 4… minutes (max 15).
    - If consent is withdrawn mid-session (privacy options), or this session's consent result disallows ads after
      the slot was reserved from cached consent, the banner is removed and any scheduled retry is cancelled, but the
      space stays until the next app start, which then does not reserve it. Eligibility is re-checked right before
      every banner creation and retry.
    - Example, small phone (320 × 568 dp): banner 50 dp, slot 65 dp + the bottom safe-area inset, reserved from the
      first frame (returning user) or once after the consent form (first run); delayed fill and no-fill change
      nothing.
- **Banner size:** anchored adaptive (`AdSize.SmartBanner` in the plugin): full width, height chosen by Google
  (50–90 dp).
- **Consent** (single owner: `MauiAdsPrivacy`; the plugin's automatic consent request is off):
  1. On app activation `MauiAdsPrivacy` runs **Google UMP** for this session. If the user's region requires it (EEA,
     UK, Switzerland, regulated US states), the consent message is shown before any ad request. A failed request is
     retried on the next activation. Settings → Privacy & ads is serialized with it: it waits for the startup flow to
     finish before opening the privacy options form, and each form dismissal is attributed to the flow that opened it.
     Settings owns the gate until its native form actually ends (its own dismissal or error event) or the app process
     restarts, even if the Settings call stops waiting after 10 minutes. There is deliberately no heuristic release.
     While the gate is held, startup consent does not run (ad eligibility keeps its last known state: the banner slot
     and any running banner are unchanged) and pressing Settings → Privacy & ads again is a silent no-op; the next
     activation after the form ends resumes the normal flow.
  2. No ad is requested until UMP reports that ads may be requested (consent check ON).
  3. After that, the Google SDK applies the user's choices through the TCF/GPP signals: if personalization was
     declined, only limited/non-personalized ads are served.
  4. **iOS ATT (W48):** requested only by `MauiAdsPrivacy`, only after this session's UMP flow has completed (form
     dismissed, or info updated with no form needed; the plugin's early "stored consent" event does not count), only
     if ads may be requested, the status is still "not determined" and the app is active. One request at a time. The
     "asked" state is kept only when the answer is determined; if iOS returns "not determined" (prompt could not be
     shown), the next activation retries. The text is `NSUserTrackingUsageDescription`, in English and Arabic
     (`ar.lproj`). If you publish an AdMob **IDFA message**, UMP shows it and the ATT prompt first, and the app's own
     request is skipped. A denial is respected and never asked again; ads continue without the IDFA.
  - Honest note: the plugin does not expose a per-request "npa" flag. "Non-personalized until consent" is achieved
    with no ad request before UMP, then the consent signals. Outside regulated regions no consent is legally required,
    and Google may personalize based on the advertising ID unless the user opted out in system settings (Android) or
    denied ATT (iOS).
- **Settings → Privacy & ads:** calls `IAdsPrivacy.ShowPrivacyOptionsAsync()` (`Wafra.UI.Services`, implemented by
  `MauiAdsPrivacy`), which reopens the UMP privacy options form. `IsPrivacyOptionsRequiredAsync()` tells whether UMP
  requires that entry point (EEA/UK).

### Ad IDs: never in the repo
| Build | Android app / banner | iOS app / banner |
|---|---|---|
| Debug (always) | Google test IDs `ca-app-pub-3940256099942544~3347511713` / `…/6300978111` | `ca-app-pub-3940256099942544~1458002511` / `…/2934735716` |
| Release | `-p:AdMobAndroidAppId=… -p:AdMobAndroidBannerId=…` | `-p:AdMobIosAppId=… -p:AdMobIosBannerId=…` |

- The app id and the banner id are chosen **as a pair** per platform (W51): production only when **both** are present
  and well-formed (`ca-app-pub-<16 digits>~<10 digits>` and `ca-app-pub-<16 digits>/<10 digits>`), otherwise **both**
  fall back to Google's test pair, so a mixed test/production pair cannot be built. `AdMobIds.IsTest` reflects the pair
  in use. Google's public **sample** publisher id `ca-app-pub-3940256099942544` is never accepted as production, even
  when passed explicitly: a normal Release gets the test pair with `IsTest=true`, a public build fails. CI step "AdMob
  ID gate self-test" checks exactly that on every run.
  - Ordinary Release build: the fallback prints warning `WAFRA_ADS` (the app never crashes for a missing
    `APPLICATION_ID` / `GADApplicationIdentifier`, but earns nothing).
  - **Store build:** `-p:WafraPublicRelease=true` makes the same case a build **error** `WAFRA_ADS` (and requires
    `-c Release`). CI sets it on the Android publish steps for a store release: a `v*` tag or a manual run with the
    `store_release` input. Use it for every local store build too (`dotnet publish … -c Release
    -p:WafraPublicRelease=true -p:AdMob…`).
- How the IDs get in:
  - Android: the app id goes into the manifest through `AndroidManifestPlaceholders` (`${admobAppId}`).
  - iOS: the app id is merged into `Info.plist` from a generated partial plist (`obj/…/WafraAdMob.partial.plist`).
  - Banner ids come from a generated `obj/…/WafraAdMobIds.g.cs`. Values are regex-validated before they are written,
    so the generated C# is always valid.
- **CI secrets** (GitHub → Settings → Secrets and variables → Actions): `ADMOB_ANDROID_APP_ID`,
  `ADMOB_ANDROID_BANNER_ID`, `ADMOB_IOS_APP_ID`, `ADMOB_IOS_BANNER_ID`. They are passed only to **Release**
  publish steps.

### Owner setup in the AdMob console (once)
1. https://admob.google.com → Apps → **Add app**. Add it twice: Android (after the app is published, link it to the
   Play listing of `com.firstsolution.wafra`) and iOS (bundle id `com.firstsolution.wafra`). Copy each **App ID** (`ca-app-pub-…~…`).
2. In each app → Ad units → **Add ad unit → Banner**, named "Wafra bottom banner". Copy the **ad unit id**
   (`ca-app-pub-…/…`).
3. Put the four IDs in the CI secrets above, or pass them with `-p:` for a local Release build. Never commit them.
4. **app-ads.txt:**
   - The developer website in Play and App Store Connect must serve `https://<your-domain>/app-ads.txt` with the line
     AdMob shows (Apps → app-ads.txt), e.g. `google.com, pub-XXXXXXXXXXXXXXXX, DIRECT, f08c47fec0942fa0`.
   - For the web build, `ads.txt` (AdSense, see below) and `app-ads.txt` can sit side by side at the domain root.
5. **Privacy & messaging:**
   - Create and publish a **European regulations (GDPR) message** for both apps (EEA, UK, Switzerland).
   - Optionally add a **US states** message.
   - For iOS, optionally an **IDFA explainer** message (shown before the ATT prompt).
   - UMP shows only published messages. Without them, EEA users get no ads.
6. Test on a device with the Debug build (test ads). To force the EEA flow, register the device as a test device
   (see the plugin's Consent docs).
7. Payments: AdMob → Payments (address, tax info, bank). The minimum payout threshold applies.

### iOS specifics
- `Info.plist` has:
  - `NSUserTrackingUsageDescription` (EN; AR in `Platforms/iOS/Resources/ar.lproj/InfoPlist.strings`);
  - Google's **SKAdNetworkItems** list (refresh it from https://developers.google.com/admob/ios/3p-skadnetworks before
    each release);
  - `MinimumOSVersion` 15.0.
- The csproj links the Swift runtime (`LinkWithSwift` target), which the GMA SDK needs.
- Not compiled on Windows; verify the first iOS build on the Mac.

### Store disclosures (authoritative)
This is the **single source** for the store privacy forms of the Android and iOS apps. RELEASE-ANDROID.md and
RELEASE-IOS.md link here; do not copy the answers elsewhere. Every build that goes to a store contains the ads SDK, so
there is no "no ads / no data collected" variant any more.

Checked against (Review 7, W47):
- **Android:** the merged manifest of the Play build (`aapt2 dump permissions`): `INTERNET`, `ACCESS_NETWORK_STATE`,
  `POST_NOTIFICATIONS`, `RECEIVE_BOOT_COMPLETED`, `VIBRATE`, `com.firstsolution.wafra.DYNAMIC_RECEIVER_NOT_EXPORTED_PERMISSION`
  (AndroidX internal) and, merged by the ads SDK, `WAKE_LOCK`, `FOREGROUND_SERVICE`,
  `com.google.android.gms.permission.AD_ID`, `READ_BASIC_PHONE_STATE`. No SMS permission (the `-p:WafraSms=true`
  sideload variant adds `RECEIVE_SMS` only), no location, contacts, storage or exact-alarm permission. Meta-data
  `com.google.android.gms.ads.APPLICATION_ID` is set; Firebase auto-init and analytics are off.
- **iOS:** the privacy manifests shipped inside the SDKs (`GoogleMobileAds.framework/PrivacyInfo.xcprivacy` from
  Jc.GMA.iOS 12.10.0 and `UserMessagingPlatform.framework/PrivacyInfo.xcprivacy` from Jc.UMP.iOS 2.7.5). The app's
  own `Platforms/iOS/Resources/PrivacyInfo.xcprivacy` (no tracking, no collected types) stays as is: Wafra's own code
  collects nothing; Xcode's privacy report merges the SDK manifests.
- Re-check both against Google's current pages before each release:
  https://developers.google.com/admob/android/privacy/play-data-disclosure and
  https://developers.google.com/admob/ios/privacy/data-disclosure.

**Google Play → App content**

| Form / question | Answer |
|---|---|
| Ads | **Yes, my app contains ads** ("Contains ads" label) |
| Advertising ID | **Yes**. Purposes: **Advertising or marketing**, **Analytics**, **Fraud prevention, security and compliance** (the SDK's uses). `AD_ID` is merged by the ads SDK. |
| Target audience and content | **18 and over only.** Do not select any under-18 age group, so the app is not in scope of the **Families policy** and AdMob must not be configured as child-directed. |
| Financial features declaration | Declare a personal-finance / **budgeting** app: no loans, no payments or money transfers, no banking, trading or crypto. If the form offers no budgeting option, choose the closest "other / personal finance management" option and describe it in those words. |
| Data safety: does the app collect or share user data? | **Yes** (the ads SDK, and FCM in builds with Firebase) |
| Encrypted in transit | **Yes** (the SDKs use HTTPS) |
| Deletion request | Data that Wafra itself stores never leaves the device (More → Settings → Reset all, or uninstall). Data collected by Google's SDK is governed by Google; say so in the privacy policy. |
| Health connect, Government, News, COVID | Not applicable |

| Data safety data type | Collected | Shared | Optional? | Purposes | Source |
|---|---|---|---|---|---|
| Location → **Approximate location** (from the IP address) | Yes | Yes | No | Advertising or marketing, Analytics, Fraud prevention | Ads SDK |
| App activity → **App interactions** (ad views/taps, app launches) | Yes | Yes | No | Advertising or marketing, Analytics, Fraud prevention | Ads SDK |
| App info and performance → **Crash logs**, **Diagnostics** | Yes | Yes | No | Analytics, Fraud prevention | Ads SDK |
| Device or other IDs (advertising ID, app set ID) | Yes | Yes | No | Advertising or marketing, Analytics, Fraud prevention | Ads SDK |
| Device or other IDs (FCM token): **only builds with Firebase** | Yes | No | Yes (announcements opt-in) | App functionality | FCM, see [NOTIFICATIONS.md](NOTIFICATIONS.md#google-play-data-safety) |
| Financial info, Messages (SMS), Personal info, Contacts, Photos, Files, Calendar, Health, Web history, precise Location | **Not collected** | No | | | budget data, SMS text and settings stay on the device |

**Apple → App Privacy** ("Data Used to Track You" / "Linked to You" / "Not Linked to You")

| Data type | Purposes | Linked to the user | Used for tracking | Source |
|---|---|---|---|---|
| Identifiers → **Device ID** (IDFA when ATT allows, IDFV) | Third-Party Advertising, Developer's Advertising or Marketing, Analytics (+ App Functionality in builds with Firebase) | Yes | **Yes** (ATT is requested) | GMA manifest (FCM: NOTIFICATIONS.md) |
| Usage Data → **Advertising Data** | Third-Party Advertising, Developer's Advertising, Analytics | Yes | No | GMA manifest |
| Usage Data → **Product Interaction** | Third-Party Advertising, Developer's Advertising, Analytics, App Functionality (UMP) | Yes | No | GMA + UMP manifests |
| Location → **Coarse Location** | Third-Party Advertising, Developer's Advertising, Analytics, App Functionality (UMP) | Yes | No | GMA + UMP manifests |
| Diagnostics → **Crash Data** | Analytics | No | No | GMA manifest |
| Diagnostics → **Performance Data** | Third-Party Advertising, Developer's Advertising, Analytics, App Functionality (UMP) | No | No | GMA + UMP manifests |
| Diagnostics → **Other Diagnostic Data** | Third-Party Advertising, Developer's Advertising, Analytics | No | No | GMA manifest |
| Financial Info, Contacts, User Content, Health, Purchases, Search/Browsing History, Sensitive Info, precise Location | **Not collected** | | | |

Also on Apple: `NSUserTrackingUsageDescription` (EN/AR) and SKAdNetworkItems are in `Info.plist`; age rating as in
RELEASE-IOS.md (the ads must not lift it: keep AdMob's max ad content rating at the default for a general audience).

**Both stores:** the **privacy policy** is [PRIVACY.md](PRIVACY.md) (EN + AR, matches the in-app "Your privacy" screen). It must name the Google Mobile Ads SDK and UMP, the advertising identifier, the
consent choices (Settings → Privacy & ads), FCM when enabled, and state that no budget, financial or SMS data is ever
shared. `app-ads.txt` must be live on the developer website before the first release with ads.

## Web

**The web ledger shows no ads, by design (review 7, W46).** An ad network's JavaScript running in the budgeting page would
have the same access as Wafra's own code: it could read the URL (deep links can carry SMS text), the rendered balances
and same-origin `localStorage` (`wafra.net.v1`, the whole ledger). Attributes such as `data-page-url` don't restrict a script.
So no third-party script ever runs on the ledger origin:

- **No ad code in Wafra.Web.** There is no AdSense host, no ad script and no ad configuration. The service worker has no ad rules.
- **Content-Security-Policy** in `src/Wafra.Web/wwwroot/index.html`: `script-src 'self' 'wasm-unsafe-eval'` (plus
  `connect-src 'self'`, `frame-src 'none'`, `object-src 'none'`, `base-uri 'self'`). An external or inline script added later
  by accident is blocked by the browser.
  - The page has no inline scripts: service-worker registration lives in `js/sw-register.js`.
  - There is no import map: `WasmFingerprintAssets=false` in Wafra.Web.csproj, so the framework files have plain names.
    The service worker's SRI-checked, versioned cache still busts caches on every deploy.
  - If you ever add an inline script, the CSP will block it. Use a file under `wwwroot/js` instead. Never loosen `script-src`.
- **Settings → "Privacy & ads" is hidden on the web.** That row exists only where the host's `IAdsPrivacy.IsSupported`
  is true, which means Android and iOS.
- **Local demo only:** `"DemoAdPlaceholder": true` in `wwwroot/appsettings.json` (`false` in the repo) registers
  `DemoAdHost`. It reserves the bottom row and draws a dashed "Ad" outline below the tab bar. There is no script and no
  network request. Use it to preview the layout; never ship it on.

**If web ad revenue is wanted:** put ads on a separate public landing or marketing site on a **different origin**, for
example `www.<domain>` vs `app.<domain>`. That site must never handle ledger data or SMS links. It's an owner task: an
approved public domain in AdSense, `ads.txt`, and Google's consent message on that site. The app origin stays ad-free and
keeps its CSP.

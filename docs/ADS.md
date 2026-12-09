# Ads

Wafra is free and shows **one Google banner** at the bottom of the app on every screen: AdMob on Android and iOS,
AdSense on the web.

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
  - A 1 px separator and 6 dp of spacing sit between the app's tab bar and the ad (AdMob accidental-click policy).
  - The slot is **0 high until an ad has loaded** and collapses again on failure, so there is never an empty grey
    bar. After a failure it retries after 1, 2, 4… minutes (max 15).
- **Banner size:** anchored adaptive (`AdSize.SmartBanner` in the plugin): full width, height chosen by Google
  (50–90 dp).
- **Consent:**
  1. At startup the plugin runs **Google UMP**. If the user's region requires it (EEA, UK, Switzerland, regulated US
     states), the consent message is shown before any ad request.
  2. No ad is requested until UMP reports that ads may be requested (consent check ON).
  3. After that, the Google SDK applies the user's choices through the TCF/GPP signals: if personalization was
     declined, only limited/non-personalized ads are served.
  4. **iOS:** after UMP has finished, if the App Tracking Transparency status is still "not determined", the app shows
     the ATT prompt. The text is `NSUserTrackingUsageDescription`, in English and Arabic (`ar.lproj`). If you publish an
     AdMob **IDFA message**, UMP shows it before the ATT prompt and the app's own request becomes a no-op. A denial is
     respected and never asked again; ads continue without the IDFA.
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

- A Release build with a missing or malformed value (expected formats: `ca-app-pub-<16 digits>~<10 digits>` and
  `…/<10 digits>`) **falls back to the test ID** and prints build warning `WAFRA_ADS`. So the app never crashes for a
  missing `APPLICATION_ID` meta-data or `GADApplicationIdentifier`, but it earns nothing. Check for the warning before
  uploading.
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
   Play listing of `com.wafra.app`) and iOS (bundle id `com.wafra.app`). Copy each **App ID** (`ca-app-pub-…~…`).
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

### Store privacy forms (update before the first release with ads)
**Google Play → App content:**
- **Ads:** "Yes, my app contains ads".
- **Advertising ID:** "Yes". Purpose: **Advertising or marketing**. The `com.google.android.gms.permission.AD_ID`
  permission is merged by the ads SDK; the CI permission check allows it.
- **Data safety:**
  - Device or other IDs: **collected and shared** (with Google, for advertising/marketing and analytics/fraud
    prevention by the ads SDK). Collection is not optional where the SDK runs; users control personalization via
    consent/ATT and system settings.
  - Approximate location (derived from IP by the ads SDK): collected and shared for advertising.
  - App interactions / diagnostics: as the AdMob SDK documents
    (https://developers.google.com/admob/android/privacy/play-data-disclosure). Copy Google's current table.
  - Financial info, messages, personal info: still **not collected**.
- **Target audience:** keep 18+. AdMob must not treat the app as child-directed.
- The ads SDK also merges `WAKE_LOCK`, `FOREGROUND_SERVICE` (no typed foreground service, so no FGS declaration is
  needed) and `READ_BASIC_PHONE_STATE` (normal permission, no prompt).

**Apple → App Privacy:**
- Change "Data Not Collected" to declare, per Google's guidance
  (https://developers.google.com/admob/ios/privacy/data-disclosure):
  - **Identifiers → Device ID** (IDFA when ATT allows): used for **Third-Party Advertising**, linked to the user: No;
    **used for tracking: Yes**, because ATT is requested.
  - **Usage Data → Advertising Data:** Third-Party Advertising.
  - **Diagnostics → Performance/Crash data** (SDK): Third-Party Advertising.
  - **Location → Coarse Location** (from IP): Third-Party Advertising.
  - Financial info and everything from the ledger: **not collected**.
- The GMA SDK ships its own `PrivacyInfo.xcprivacy`. The app's manifest stays as is.



## Web

The website shows one Google AdSense banner at the very bottom of the app, below the tab bar, separated by a 1px line and
8px of spacing so it can't be tapped by accident. Bottom sheets, the keypad, toasts and the FAB always sit above it.

**Off by default.** `src/Wafra.Web/wwwroot/appsettings.json` ships empty:

```json
{ "Ads": { "PublisherId": "", "SlotId": "", "DemoPlaceholder": false } }
```

With these values empty, nothing is shown, no slot is reserved and the AdSense script is never requested.

- `PublisherId`: the AdSense publisher id, `ca-pub-` plus digits.
- `SlotId`: the numeric id of a display ad unit. You create it in AdSense: Ads → By ad unit → Display ads.

The banner turns on only when BOTH ids are set and valid. The script then loads from `pagead2.googlesyndication.com`.

- **No fill:** if no ad fills (`data-ad-status="unfilled"`), or the script is blocked, the slot collapses to 0 height. The layout then gives the space back.
- **Local demo:** `DemoPlaceholder: true` draws a dashed "Ad" box and makes no network request. Never ship it.

**Privacy.**
- AdSense receives only an empty slot element and the site's base URL (`data-page-url` = origin + base path). It never gets the route, the query (a deep link can carry SMS text), page text or any financial data.
- The service worker never caches ad traffic: requests to `googlesyndication.com`, `doubleclick.net`, `googleadservices.com`, `adtrafficquality.google` and `fundingchoicesmessages.google.com` always go to the network.
- Settings → "Privacy & ads" on the web explains that Google's consent message manages ad choices. There is no native form on the web.

**Owner tasks (required before any ad shows):**
1. AdSense only serves on an **approved public domain**. Deploy the site to its real domain, add that domain in AdSense (Sites), and wait for approval. `localhost`, preview URLs and unapproved domains get no ads.
2. Add `ads.txt` at the domain root, with the line AdSense gives you.
3. In AdSense → Privacy & messaging, publish a **GDPR consent message** (EEA/UK/CH) using Google's certified CMP. It shows on the site automatically; the app needs no code for it.
4. Create one display ad unit, then put the publisher id and slot id in `wwwroot/appsettings.json` of the deployed build only. Keep the repo copy empty.
5. Check the AdSense policy on ad placement: the banner must not sit next to the tab bar buttons. The 1px separator and spacing exist for this, so don't remove them.

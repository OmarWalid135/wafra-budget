# Notifications: on-device reminders + Firebase Cloud Messaging

Wafra has two notification layers (SPEC v4 B):

| Layer | What | Where it runs | Data that leaves the phone |
|---|---|---|---|
| **1. Reminders** (default) | bills/installments due, friends' debts, budget ≥ 90 % / over, goal behind, daily "log today's spending?" nudge, quiet hours | Computed on the device by Core (`NotificationPlan`), scheduled with the OS (Android AlarmManager, iOS UNUserNotificationCenter) through **Plugin.LocalNotification**. The web build uses the browser Notification API. | **Nothing.** Works offline. |
| **2. Announcements** (optional, opt-in) | "New version", tips, future partner-sync alerts | **Firebase Cloud Messaging (FCM)** topics `announcements-ar` / `announcements-en` | An FCM registration token (a random device ID) and the topic subscription. **No financial data is ever sent to Firebase.** |

Hosts cancel all scheduled reminders and schedule the next 14 days (max 60) after every save and every resume, so
reminders always match the data.

## How the app is wired (for engineers)

| | Android / iOS (Wafra.App) | Web (Wafra.Web) |
|---|---|---|
| Reminders | `MauiNotificationService` → Plugin.LocalNotification 14.2 (built for .NET 10 MAUI). Android channel **`reminders`** (+ `announcements` for FCM), inexact scheduling (**no exact-alarm permission**). | `WebNotificationService` → `Notification` API via the service worker's `showNotification`. |
| Permission | Android 13+ `POST_NOTIFICATIONS` runtime prompt; iOS `UNUserNotificationCenter` prompt. Asked only from the setup wizard's step 8 or Settings → Notifications, never at first launch. | `Notification.requestPermission()` from the same places. |
| Tap | the notification's deep link (`wafra://…`) goes to `AppState.HandleDeepLinkAsync` (cold start: queued until the WebView is ready). | the service worker focuses/opens the app with `#link=wafra://…` (W65: URL fragment, never sent to the host; only allowlisted screen links are accepted, `WebLaunchLink`: no SMS text, capture links or amounts). |
| Remote push | FCM via **Plugin.Firebase.CloudMessaging 4.0.1** (one API over Google's official Android binding `Xamarin.Firebase.Messaging` and the iOS Firebase binding). Behind a **feature flag**: enabled only when the Firebase config file exists (below). Foreground messages are shown as local notifications. | Not in v4 (FCM web push is a later option). |

### Feature flag: builds work without Firebase

`src/Wafra.App/Wafra.App.csproj` turns FCM on per platform **only if** the config file is present:

| Platform | File (git-ignored, never committed) |
|---|---|
| Android | `src/Wafra.App/Platforms/Android/google-services.json` |
| iOS | `src/Wafra.App/Platforms/iOS/GoogleService-Info.plist` |

If the file is missing, the Firebase packages are not referenced, the `WAFRA_FCM` symbol is not defined, and the app
builds and runs with local reminders only. `-p:WafraDisableFcm=true` forces FCM off even when the file is present.

Those two files are **not secrets in the cryptographic sense** (they ship inside every APK/IPA), but they identify
the owner's Firebase project, so they stay out of the public repo and are injected by CI.

## Owner setup (one time, on the owner's accounts)

### 1. Create the Firebase project
1. https://console.firebase.google.com → **Add project** → name `wafra` → **disable Google Analytics** (not needed;
   keeps the privacy statement simple) → Create. The Spark (free) plan is enough: FCM is free.
2. Project settings → **Cloud Messaging**: make sure "Firebase Cloud Messaging API (V1)" is enabled.

### 2. Add the Android app
1. Project overview → **Add app → Android** → package name **`com.firstsolution.wafra`**, nickname "Wafra Android". The SHA-1
   is not needed for FCM.
2. Download **`google-services.json`**. For a local build, copy it to `src/Wafra.App/Platforms/Android/`.
3. For CI: base64 it and add the repository secret **`FIREBASE_ANDROID_JSON_B64`**:
   ```powershell
   [Convert]::ToBase64String([IO.File]::ReadAllBytes("$HOME\Downloads\google-services.json")) | Set-Clipboard
   ```
   GitHub → Settings → Secrets and variables → Actions → New repository secret.

### 3. Add the iOS app and the APNs key (on the owner's Apple account; never in the repo)
1. Firebase → **Add app → iOS** → bundle ID **`com.firstsolution.wafra`** → download **`GoogleService-Info.plist`**; on the Mac
   copy it to `src/Wafra.App/Platforms/iOS/`, and for CI add the secret **`FIREBASE_IOS_PLIST_B64`**
   (`base64 -i GoogleService-Info.plist | pbcopy`).
2. https://developer.apple.com/account → Identifiers → `com.firstsolution.wafra` → enable **Push Notifications** → Save, then
   regenerate/download the App Store provisioning profile (Xcode → Settings → Accounts → Download Manual Profiles).
3. Keys → **+** → name "Wafra APNs", tick **Apple Push Notifications service (APNs)** → Continue → Register →
   **Download the `.p8` once** (Apple never shows it again). Note the **Key ID** and your **Team ID**.
4. Firebase → Project settings → Cloud Messaging → *Apple app configuration* → **APNs Authentication Key → Upload** →
   the `.p8`, Key ID, Team ID.
5. Store the `.p8` in the password manager and **delete it from Downloads**. It is never committed (`*.p8` is git-ignored)
   and never sent to anyone. One APNs key works for both development and production.
6. With the plist present, the iOS build adds the `aps-environment` entitlement
   (`Platforms/iOS/Entitlements.Fcm.plist`) automatically.

### 4. Send an announcement from the Firebase console
1. Firebase → **Messaging** (Engage) → **Create your first campaign → Firebase Notification messages**.
2. Title + text, **in one language per campaign**. Do **not** put amounts, names or any personal or financial data in
   announcements.
3. Target → **Topic** → `announcements-ar` (Arabic users) or `announcements-en` (English users). Send a second campaign
   for the other language.
4. Scheduling: "Now" or a date (the user's local time zone option is available).
5. Optional *Additional options → Custom data*: `link` = `wafra://home` (or another deep link from the list in
   `AppState.DeepLinks.cs`) opens that screen when tapped.

Devices subscribe to `announcements-<lang>` **only after the user turned notifications on**, and switch topics when
the language changes. Turning notifications off unsubscribes from both topics, turns FCM auto-init off and deletes
the token.

**Consent before any token (W23).** `firebase_messaging_auto_init_enabled` and `firebase_analytics_collection_enabled`
are `false` in the Android manifest, and `FirebaseMessagingAutoInitEnabled` / `FIREBASE_ANALYTICS_COLLECTION_ENABLED`
are `NO` in the iOS `Info.plist`. So an FCM build creates **no registration token** until the opt-in, when
`FcmBridge` sets `AutoInitEnabled = true`.

**Consent state (W29/W34).** Three `Preferences` keys: `wafra.fcm.consent`, `wafra.fcm.cleanup` and
`wafra.fcm.topic`.
- **Opt-in:** consent is written before auto-init is enabled.
- **Withdrawal:** the cleanup flag is written first. Then auto-init is always turned off, both topics are unsubscribed,
  and the token is always deleted.
- **Failure:** if token deletion fails (Android or iOS error), the flag stays set and the cleanup is retried at the next
  start and on every reschedule.
- **Reconcile:** the first opt-in sync after each start unsubscribes every known topic except the wanted one.
- **Never opted in:** a user who never opted in is never touched (no token is created).

"Opted in" means OS permission granted **and** Wafra's Settings → Notifications on (a non-empty reminder plan).

## Privacy statement (add to the privacy policy page)

> **Notifications.** Wafra's reminders (bills, debts, budgets, goals, daily nudge) are calculated and scheduled on
> your device; no data leaves it. If you turn on notifications, the app also registers with Google Firebase Cloud
> Messaging to receive general announcements (for example, a new version). For this, Firebase receives a random device
> token and the announcement topic (your app language). We never send your transactions, balances, debts or any other
> financial data to Firebase or anyone else. You can turn notifications off at any time in Settings → Notifications
> or in your phone's settings; this also unsubscribes from announcements.

## Store privacy forms: what changes when FCM is enabled

The complete store answers (ads SDK + FCM) are in [ADS.md → Store disclosures](ADS.md#store-disclosures-authoritative); that table is authoritative. This section
only explains the FCM part, which applies when a build ships **with FCM**:

### Google Play: Data safety
- *Does your app collect or share any of the required user data types?* **Yes**.
- Data type: **Device or other IDs** (the FCM registration token).
  - Collected: **Yes**. Shared: **No** (Google acting as a service provider for the developer is not "sharing").
  - Processed ephemerally: No. Required or optional: **Optional** (only after the user turns on notifications).
  - Purpose: **App functionality** (delivering notifications). Not used for analytics, ads or personalisation.
- Encrypted in transit: **Yes** (FCM uses TLS). Deletion: users can request deletion (turning notifications off or
  uninstalling invalidates the token).
- Financial info and personal info: **not collected** (the ads SDK's data types are listed in ADS.md).
- Also declare in *App content → Permissions*: `POST_NOTIFICATIONS` (Android 13+). No exact-alarm permission is used.

### Apple: App Privacy ("nutrition label")
- Add **App Functionality** as a purpose of **Identifiers → Device ID** (FCM itself: not linked, not tracking; the
  ads SDK's use of the same type makes the combined answer linked + tracking, see ADS.md).
- Financial info, contacts and the ledger stay **not collected**.
- `PrivacyInfo.xcprivacy`: Firebase's own SDKs ship their privacy manifests; the app's manifest keeps
  `NSPrivacyTracking = false`.

## Web reminders: honest limits

The website has no server, so it cannot push while closed:
- Reminders fire only **while a Wafra tab or the installed PWA is open** (timers for items due during the session),
  and on every open the app shows what became due since the last visit (the Today briefing covers the rest).
- iOS Safari shows web notifications **only for a PWA added to the Home Screen** (iOS 16.4+), never in a normal tab.
- The browser may throttle timers in background tabs; a reminder can arrive late, never early.
- For reliable reminders, use the Android/iOS app.

## Testing checklist
- Android 13+: first prompt appears at wizard step 8 / Settings, not at launch; "Send test notification" shows one on
  channel `reminders`; tapping it opens the right screen; reboot keeps scheduled reminders.
- Android: `adb shell dumpsys alarm | grep com.firstsolution.wafra` lists the scheduled reminders.
- iOS: test on a real device (the simulator cannot receive APNs push); for FCM test, run without the debugger.
- FCM: Firebase console → Messaging → *Send test message* to the device token (shown in debug logs only on Debug
  builds) or to the topic.

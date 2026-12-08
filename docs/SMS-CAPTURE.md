# Bank SMS capture (SPEC v4 C)

Wafra turns a bank SMS such as *"10.000 JOD debited … CARREFOUR … card 1234 …"* into a pending transaction the user
confirms with one tap (or that is added automatically by a learned rule). The parsing is pure on-device Core code
(`SmsParser` / `WafraService.IngestSms`).

## How it reaches the app

| Platform | Path | Permission | Build |
|---|---|---|---|
| Android, direct APK | `SmsReceiver` (`SMS_RECEIVED` broadcast) works even when the app is closed | `RECEIVE_SMS` only: **never `READ_SMS`; the inbox is never read or scanned** | `-p:WafraSms=true` (explicit) |
| Android, Play Store | **Share → Wafra** from the SMS app (`ShareToWafraActivity`, `text/plain`) → `AppState.IngestSharedSmsAsync(..., CaptureOrigin.Shared)` (always a pending capture) | none | **default** (`WafraSms=false`) |
| iOS | Apple Shortcuts personal automation → **Open URL** `wafra://sms?sender=…&text=…` | none (the user builds the automation) | always |
| Web | Settings → Bank SMS → **Paste SMS** | none | always |

### Android receiver flow (`src/Wafra.App/Platforms/Android/Sms/`)
1. Android delivers the message parts. `SmsReceiver` joins a multipart message, groups the parts by sender, and keeps
   only senders in the **allowlist cache** (`sms-allowlist.json` in app data). The cache holds sender IDs only and is
   rewritten after every save. Messages from any other sender are dropped at once, without being parsed.
2. `SmsIngestHost` calls `AppState.IngestSmsAsync(sender, body, receivedAtUtc, CaptureOrigin.Receiver)` with a single
   writer per attempt:
   - If the app UI is open, the live `AppState` runs it inside the BlazorWebView dispatcher.
   - If the app is closed, a short-lived `AppState` runs on its **own** `SqliteWafraStore` instance
     (`CreateSibling()`), so it tracks its own revision.
3. **W18 revision CAS.** The state row carries a persisted `rev`. Every save re-reads the revision inside the SQLite
   transaction and throws `StoreConflictException` if another writer saved since this instance loaded. A UI that loaded
   before a headless capture therefore cannot overwrite it: its save is refused (`LastSaveFailure = Conflict`) and it
   reloads on `ExternalChange`. Tests: `tests/Wafra.Host.Tests`.
4. **W19 commit-then-notify.** The notification is shown, and `ExternalChange` raised, only when the outcome says
   `Saved`. On failure (conflict or I/O), the host retries **once** within the same receiver `goAsync` window by
   replaying the ingest on freshly loaded state. This is idempotent: fingerprint de-dup and the deterministic
   `tx_<captureId>` = `tx_cap_<hash>` (`CaptureTxId`). The text exists only in memory during that window. After the retry, the host gives up and logs
   only the exception type or status.
5. Core returns `ignored_sender | ignored_unparsed | duplicate | pending | auto_added`. For `pending` and `auto_added`,
   the localized notification is shown on the **"Bank SMS"** channel (`captures`). Tapping it opens
   `wafra://capture/<id>`: the keypad prefilled with amount, wallet, merchant and time.
   - `auto_added` notifications have an **Undo** button. It is the app's own action on its own notification, so it
     calls `AppState.UndoCaptureFromNotificationAsync(txId)` directly, while a bare `wafra://undo-capture/…` link asks
     for confirmation.
6. **W25:** `receivedAt` is the PDU timestamp as a UTC instant (`DateTimeOffset.FromUnixTimeMilliseconds`). The host
   never formats it; Core converts it to local time to infer the date.
7. **The raw text is never written to disk or logs.** Only the parsed fields and a SHA-256 fingerprint (for
   de-duplication) are stored. Errors log only the exception type.

### Build flavours (W30)
```powershell
# Google Play (DEFAULT): no SMS permission; share target + paste only
dotnet publish src/Wafra.App/Wafra.App.csproj -f net10.0-android -c Release
# Direct APK (website / sideload), or Play once the declaration is approved: SMS receiver ON
dotnet publish src/Wafra.App/Wafra.App.csproj -f net10.0-android -c Release -p:WafraSms=true
```
CI (`.github/workflows/dotnet.yml`, job `android`) builds both, as `wafra-android-play` and `wafra-android-apk-sms`. It
fails if the Play APK requests any SMS permission, if the SMS APK lacks `RECEIVE_SMS` or requests `READ_SMS`, or if
either requests an exact-alarm permission (checked with `aapt2 dump permissions`).

With `WafraSms=false` (the default), the receiver class and its `[assembly: UsesPermission("android.permission.RECEIVE_SMS")]` are
not compiled. The merged manifest then contains **no** SMS permission. Check with:
`aapt2 dump permissions <apk>`, or look in `obj/.../android/AndroidManifest.xml`.

## Google Play policy (checked 2026-12-08)

Policy: **"Use of SMS or Call Log permission groups"**, https://support.google.com/googleplay/android-developer/answer/10208820
(form how-to: https://support.google.com/googleplay/android-developer/answer/9214102).

What the policy says (quoted):
- *"Only access Call Log or SMS permissions when your app falls within permitted uses"*. The permitted uses are
  *"default SMS handling, default Phone handling, or Assistant handling capability."*
- *"Google Play may provide a temporary exception to apps that aren't Default SMS, Phone, or Assistant handlers"*
  when the permission is needed for critical core functionality and no alternative method currently provides it.
- The exception list includes **"SMS-based money management"** (example: *"apps that track and manage budget"*). It
  covers `READ_SMS`, `RECEIVE_MMS`, `RECEIVE_SMS`, `RECEIVE_WAP_PUSH` and is **"subject to Google Play review and
  approval."**
- The spyware rule also applies: *"personal loans or budgeting apps may not exfiltrate or share non-financial or
  personal SMS history."*

**Honest assessment:**
- The exception **exists** and fits Wafra (a budget app; we only ask for `RECEIVE_SMS`).
- It is **temporary and discretionary**. Approval is not guaranteed, and a reviewer may argue that the share target is
  an "alternative method".
- Review can take **several weeks**, and the release stays *pending publication* meanwhile.
- If the use changes later, the form must be submitted again.

### Permissions Declaration Form (Play Console)
1. Upload the AAB built with `-p:WafraSms=true` to a testing track (internal testing is enough to start the review).
2. **App content → Sensitive app permissions / Permissions Declaration Form → Start**.
3. *Permissions*: confirm `RECEIVE_SMS` (and only it).
4. *Core functionality*: tick **SMS-based money management**.
5. *Description* (paste and adapt):
   > Wafra is a personal budgeting app. Its core feature is turning the bank and e-wallet transaction SMS that the
   > user receives into budget entries, so spending is tracked without manual typing. The app requests RECEIVE_SMS
   > only (not READ_SMS) and never reads the SMS inbox. Incoming messages are filtered on the device against a list
   > of bank sender IDs that the user approves in the app (Settings → Bank SMS). Messages from any other sender are
   > discarded immediately without being processed. Approved messages are parsed entirely on the device for the
   > amount, merchant and date. The raw message text is never stored, logged or transmitted. The app has no account
   > and no server, and no SMS data ever leaves the device. The user confirms each captured transaction (or creates a
   > rule for a merchant) and can switch the feature off at any time. Without the permission the user must copy every
   > bank SMS manually, which defeats the budget-tracking purpose.
6. *Review instructions*:
   > Open the app → finish the 8-step setup → Settings → Bank SMS → enable, approve sender "Arab Bank" → grant the
   > SMS permission. Send an SMS from a sender named "Arab Bank" (or use "Test with sample SMS") with the text
   > "تم خصم 10.000 دينار من بطاقتك 1234 لدى CARREFOUR". A notification appears; tap it to confirm the expense.
7. *Video*: a 30–60 s screen recording (YouTube **unlisted** link). It shows the permission prompt with the in-app
   explanation, an SMS arriving, the notification, and the confirmed transaction.
8. *Access*: "All functionality is available without special access" (no login).
9. Confirm the declarations → Save → send the release for review.
10. Also update **Data safety** (below) in the same submission.

### If it is rejected
- **Play:** publish the default build (no `WafraSms`). Users then capture with **Share → Wafra** or Paste. No
  SMS permission is declared, so no declaration is needed. Remove the declaration and resubmit.
- **Direct APK** (website download): build with `-p:WafraSms=true`. Explain in the download page that Play users get the share
  flow instead.
- Optional fallback, not implemented: a `NotificationListenerService` that reads the SMS app's notifications. It needs
  the "Notification access" special permission, which Play also restricts, so it is not recommended.

## iOS: Shortcuts automation (user setup, shown in-app in AR/EN)

iOS gives apps no SMS access. The user creates a **personal automation** once per bank:

| # | English | العربية | Screenshot |
|---|---|---|---|
| 1 | Open **Shortcuts** → **Automation** → **+** → **Message** | افتح **الاختصارات** ← **الأتمتة** ← **+** ← **رسالة** | `[screenshot: ios-sms-1]` |
| 2 | **Sender** → choose/type the bank (e.g. *Arab Bank*); optionally *Message Contains* "JOD" | **المرسل** ← اختر البنك (مثل *Arab Bank*)؛ اختياريًا *تحتوي الرسالة* «دينار» | `[screenshot: ios-sms-2]` |
| 3 | Select **Run Immediately** (and turn off *Notify When Run*) → Next | اختر **تشغيل فورًا** (وأوقف *الإشعار عند التشغيل*) ← التالي | `[screenshot: ios-sms-3]` |
| 4 | **New Blank Automation** → add action **URL Encode**, input = *Shortcut Input → Content* | **أتمتة جديدة فارغة** ← أضف إجراء **ترميز URL**، المُدخل = *مُدخل الاختصار ← المحتوى* | `[screenshot: ios-sms-4]` |
| 5 | Add action **Open URLs** with `wafra://sms?sender=Arab%20Bank&text=` followed by the *URL Encoded Text* variable | أضف إجراء **فتح عناوين URL**: `wafra://sms?sender=Arab%20Bank&text=` ثم متغير *النص المرمّز* | `[screenshot: ios-sms-5]` |
| 6 | Done. Test by forwarding yourself a sample bank SMS | تم. جرّب بإرسال رسالة بنك تجريبية | `[screenshot: ios-sms-6]` |

Notes:
- The **URL Encode** step is required. Arabic text and spaces must be percent-encoded as UTF-8, otherwise iOS refuses
  to open the URL.
- Keep `text=` as the **last** parameter.
- The app registers the `wafra` URL scheme (`Info.plist` `CFBundleURLTypes`). `OpenUrl` passes the URL unchanged to
  `AppState.HandleDeepLinkAsync`, which decodes it and calls `IngestSms(..., userShared: true)`. The text is parsed and
  then discarded.
- "Run Immediately" for message automations needs iOS 17+. On older iOS, the user taps a banner to run it.
- To verify on a device (Mac/iPhone needed), send yourself
  `تم خصم 10.000 دينار من بطاقتك 1234 لدى CARREFOUR & CO`. The capture must show the merchant "CARREFOUR & CO"
  (this checks that `&` arrives as `%26`).

## Privacy wording (privacy policy)

> **Bank SMS (optional).** If you turn on Bank SMS capture, Wafra reads incoming SMS **only from the bank senders you
> approve**, on your device, to create budget entries. The message text is processed in memory and discarded; only
> the amount, merchant, date and a one-way fingerprint (to avoid duplicates) are saved, on your device. SMS content
> is never uploaded or shared. On iPhone, this works only through a Shortcuts automation you create yourself.

## Store privacy forms

### Google Play Data safety
- For a build with `WAFRA_SMS`, the SMS content is processed on the device only and never leaves it.
- Under Play's definitions, data that is processed only on the device and never transmitted is **not "collected"**.
  So *Messages → SMS or MMS* stays **not collected**. Keep the wording above in the privacy policy, because the
  Permissions Declaration reviewer checks it.
- "Financial info → Purchase history" is likewise on-device only, so it is not collected.
- If FCM is enabled, the separate device-ID entry from `docs/NOTIFICATIONS.md` still applies.

### Apple App Privacy label
- No change: Shortcuts runs on the device and the text never leaves it ("Data Not Collected" for messages and
  financial info).

## Test checklist
- `-p:WafraSms=true` APK on Android 13+:
  - Grant the permission from Settings → Bank SMS.
  - Simulate an SMS with `adb emu sms send "Arab Bank" "..."`, or use the emulator's *Extended controls → Phone*.
  - Check three cases: app closed, app in the background, and app open.
  - Exactly one pending capture must appear, plus a notification. Re-sending the same SMS must give `duplicate`.
- An SMS from a non-approved sender produces no notification.
- The default (Play) APK has no `RECEIVE_SMS` (CI asserts this).
- Share → Wafra works on both flavours.
- `adb logcat | grep -i wafra` must never show message text.

# Mobile & Web Install: Android, iOS, Website

There is one codebase (`app/`) and three ways to run it, all at $0. Native store listings are paid options for later.

| Platform | How | Cost |
|---|---|---|
| Website | Open the CloudFront URL in any modern browser | $0 |
| Android | (a) Install the PWA from Chrome, or (b) sideload the debug APK built by GitHub Actions | $0 |
| iOS | Safari → Share → Add to Home Screen (PWA, runs standalone and offline) | $0 |

## 1. Website

Open `https://<distribution>.cloudfront.net/` (see [DEPLOY-AWS.md](DEPLOY-AWS.md)). It works in Chrome, Edge, Safari and Firefox. After the first visit it also works offline. On desktop Chrome or Edge, the install icon in the address bar adds it as an app.

## 2. Android

### Option A: PWA (recommended for most users)

1. Open the Wafra link in **Chrome**.
2. Tap **⋮ → Install app** (or **Add to Home screen**).
3. Long-press the icon and choose **Add expense / أضف مصروف** to jump straight to the keypad.

<div dir="rtl">

**بالعربية:** افتح الرابط في **كروم**، ثم ⋮ ← **تثبيت التطبيق**. اضغط مطوّلًا على الأيقونة لتظهر **أضف مصروف**.

</div>

### Option B: Native APK (sideload)

The APK is a Capacitor shell (`com.wafra.app`) that loads the same `app/` files from inside the APK. It needs no internet, ever.

**Build it in CI.** No local Android SDK is needed.
1. Push to `main`, or open **GitHub → Actions → android → Run workflow**.
2. When the workflow finishes, download the **`wafra-debug-apk`** artifact (a zip that contains `app-debug.apk`). Artifacts are kept for 30 days.

**Install on the phone:**
1. Copy `app-debug.apk` to the phone, using Google Drive, WhatsApp to yourself, or USB.
2. Tap the file. Android asks you to allow **Install unknown apps** for the app you opened it from (Files, Drive or Chrome), so allow it.
3. Tap **Install**. Play Protect may warn about an unknown developer. Choose **Install anyway**. This is expected for a debug build.
4. To update, install a newer APK over the old one. Data is kept because debug builds share the same signing key **on the same CI runner image**. If an install fails with "signature conflict", uninstall first and restore from a backup.

<div dir="rtl">

**بالعربية:** انسخ الملف `app-debug.apk` إلى الهاتف واضغط عليه. اسمح بـ **تثبيت التطبيقات غير المعروفة** للتطبيق الذي فتحت منه الملف، ثم **تثبيت**. إذا ظهر تحذير Play Protect اختر **التثبيت على أي حال**. **قبل أي تحديث صدّر نسخة احتياطية** من الإعدادات.

</div>

> **Data is separate per install type.** The PWA (Chrome) and the APK each have their own storage. To move from one to the other, export a backup in the first and import it in the second: **More → Settings**.

**Local build (optional):** requires Node 24+, JDK 21 and the Android SDK.
```bash
npm ci
npx cap add android      # first time only; android/ is git-ignored
npx cap sync android     # after every change in app/
cd android && ./gradlew assembleDebug
```

## 3. iOS (iPhone / iPad)

iOS only lets you install web apps from **Safari**. Chrome and other browsers on iOS also use Safari's engine, but use Safari to be safe.

1. Open the Wafra link in **Safari**.
2. Tap the **Share** button (the square with an arrow ⬆️ at the bottom).
3. Scroll down and tap **Add to Home Screen**.
4. Keep the name **Wafra**, then tap **Add**.
5. Open Wafra from the Home Screen icon. It runs full screen and works offline.

<div dir="rtl">

### بالعربية: التثبيت على آيفون

1. افتح رابط وفرة في متصفح **سفاري**.
2. اضغط زر **المشاركة** (المربع والسهم ⬆️ أسفل الشاشة).
3. مرّر للأسفل واختر **إضافة إلى الشاشة الرئيسية**.
4. أبقِ الاسم **Wafra** ثم اضغط **إضافة**.
5. افتح وفرة من الأيقونة. سيعمل بملء الشاشة ودون إنترنت.

</div>

**iOS limitations:**
- No home-screen **shortcut** ("Add expense"). Use the "Open app on keypad" setting instead.
- Storage for an installed web app is separate from Safari's. **Install first, then start entering data.**
- iOS may clear the data of web apps that go unused for a long time, so export backups regularly.

## 4. Paid paths (later, owner's decision)

| Store | One-time / yearly cost | Also needs | Notes |
|---|---|---|---|
| **Google Play** | **$25 one-time** developer account | A release keystore, stored as GitHub Secrets by the owner and never in the repo, plus a privacy policy URL | The same Capacitor project. Add a signed `bundleRelease` (AAB) job. Play's review requires target API levels to stay current. |
| **Apple App Store** | **$99/year** Apple Developer Program | **A Mac with Xcode** (or a paid macOS CI runner), a privacy policy, and App Review | Run `npx cap add ios`. Apple may reject "thin web wrappers", so the native shell would need native value (for example local notifications). |

Until then, the PWA on iOS and the APK or PWA on Android cover every user at $0.

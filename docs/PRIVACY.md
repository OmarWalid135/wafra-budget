# Wafra privacy policy | سياسة خصوصية وفرة

Store-ready text. Host it at the privacy-policy URL of Google Play and the App Store (for example
`https://<your-domain>/wafra/privacy.html`). Fill in the two owner fields marked `<…>` before publishing.
The in-app screen **More → Your privacy** (`src/Wafra.UI/Components/More/PrivacyPanel.razor`, strings in
`src/Wafra.UI/Services/LocStrings.Privacy.cs`) says the same thing in plain language. The store forms are in
[ADS.md → Store disclosures](ADS.md#store-disclosures-authoritative). **Change all three together.**

- Effective date: 9 December 2026
- Publisher: `<owner name>`, contact: `<owner email>`

---

## English

**Wafra is a personal budget app for adults (18+). It has no account and no server for your data. Everything you enter
is saved in the app's own storage on your device. We, the makers of Wafra, receive none of your financial data.**

### What stays on your device
- Every amount, wallet, budget, goal, debt, note and setting you enter.
- Bank SMS (Android direct version; iPhone via Shortcuts; or text you paste): the message is read on your device. Only
  its details (bank, amount, merchant, the card's last 4 digits, date) and a one-way fingerprint used to avoid
  duplicates are kept. The SMS text itself is never stored or sent.
- Wafra's own code contains no analytics, no tracking and no crash reporting.

### What leaves your device only when you do it
- **Backup and CSV export:** a file you save or send wherever you choose.
- **Household share:** a file you send to your partner yourself (for example on WhatsApp). There is no sync server.
- **WhatsApp reminders:** the message (name, amount, due date) is sent only when you press Send in WhatsApp.
- **Your phone's own backup** (Google backup on Android, iCloud on iPhone), if you turned it on, can include Wafra's data
  in your account. That is your account; we cannot see it.
- **Optional desktop AI connector (Wafra MCP):** if you install it and connect it to an AI assistant, that assistant
  reads the ledger file you point it to and handles it under its provider's terms. It runs on your computer and talks to
  the assistant only through local input/output; Wafra itself sends nothing.

### Ads (Android and iPhone app)
- The free app shows one Google AdMob banner. To show and measure ads, Google's Mobile Ads SDK receives device
  information such as the IP address (from which an approximate location is derived), ad interactions, diagnostics and,
  depending on your choices, the device advertising ID (on iPhone only if you allow tracking).
- The SDK **never receives your financial data**: no amounts, categories, merchants, notes or SMS. No keywords, content
  URL or custom targeting are ever sent.
- Consent: Google's consent tool (UMP) asks where the law requires it (EEA, UK, Switzerland and some US states). You can
  change your choices any time in More → Settings → Privacy & ads. On iPhone you can also change the tracking
  permission in the system Settings.
- The **web version shows no ads** and loads nothing from other websites.

### Notifications
- Reminders are scheduled on your phone (or, on the web, in your browser) and need no server.
- App versions that include news announcements use Google Firebase Cloud Messaging: when you turn notifications on, the
  app registers a device token and subscribes to the announcement topic for your language. Turning notifications off
  removes the subscription. No financial data is sent.

### Third parties
| Who | Where | What they receive | Their policy |
|---|---|---|---|
| Google AdMob (Mobile Ads SDK) and Google UMP | Android and iPhone app | Device info, IP address, ad interactions, diagnostics, advertising ID per your choices | https://policies.google.com/privacy and https://policies.google.com/technologies/partner-sites |
| Google Firebase Cloud Messaging | Only app versions with announcements, after you turn notifications on | Device token, language topic | https://firebase.google.com/support/privacy |
| Your web host | Web version | Like any website: your browser downloads Wafra's files, so the host sees the request (IP address, time) | `<host's policy>` |

### Deleting your data
- More → Settings → Delete all data erases all of Wafra's data on the device (or in the browser). Uninstalling the app,
  or clearing the site's data in the browser, does the same.
- There is no account, so there is nothing else to delete. Files you exported or shared stay wherever you put them.
- Data received by Google is governed by Google; use the ad choices above and Google's own controls.

### Children
Wafra is for adults (18+) and is not directed at children.

### Changes
If this policy changes, the new version is published here, in the app and on the store page, with a new effective date.

---

## العربية

**وفرة تطبيق ميزانية شخصية للكبار (18+). ما فيه حساب، وما عنّا سيرفر لبياناتك. كل إشي بتدخله بينحفظ بتخزين التطبيق
نفسه على جهازك. إحنا، صانعي وفرة، ما بيوصلنا أي إشي من بياناتك المالية.**

### شو بيضل على جهازك
- كل مبلغ ومحفظة وميزانية وهدف ودين وملاحظة وإعداد بتدخله.
- رسائل البنك (نسخة أندرويد المباشرة، الآيفون عن طريق الاختصارات، أو نص بتلصقه): الرسالة بتنقرأ على جهازك. بنحتفظ
  بتفاصيلها بس (البنك، المبلغ، التاجر، آخر 4 أرقام من البطاقة، التاريخ) وبصمة باتجاه واحد لمنع التكرار. نص الرسالة
  نفسه ما بينحفظ وما بينبعث أبداً.
- كود وفرة نفسه ما فيه تحليلات ولا تتبّع ولا تقارير أعطال.

### شو بيطلع من جهازك بس لما إنت تعمل هيك
- **النسخة الاحتياطية وتصدير CSV:** ملف إنت بتحفظه أو بتبعثه وين ما بدك.
- **مشاركة البيت:** ملف إنت بتبعثه لشريكك بنفسك (مثلاً على واتساب). ما في سيرفر مزامنة.
- **تذكيرات واتساب:** الرسالة (الاسم، المبلغ، تاريخ الاستحقاق) بتطلع بس لما تضغط «إرسال» بواتساب.
- **النسخ الاحتياطي تبع تلفونك** (نسخ Google على أندرويد، iCloud على الآيفون)، إذا مشغّله، ممكن يشمل بيانات وفرة
  بحسابك إنت. هذا حسابك، وإحنا ما منشوفه.
- **موصّل الذكاء الاصطناعي الاختياري على الكمبيوتر (Wafra MCP):** إذا نزّلته ووصلته بمساعد ذكاء اصطناعي، المساعد
  بيقرأ ملف السجل اللي بتحدده وبيتعامل معه حسب شروط مزوّده. بيشتغل على كمبيوترك وبيحكي مع المساعد بس عن طريق
  الإدخال والإخراج المحلي؛ وفرة نفسها ما بتبعث إشي.

### الإعلانات (تطبيق أندرويد والآيفون)
- التطبيق المجاني بيعرض إعلان واحد من Google AdMob. عشان يعرض الإعلانات ويقيسها، أداة إعلانات Google بتستلم معلومات
  عن الجهاز مثل عنوان IP (ومنه بينعرف الموقع التقريبي)، والتفاعل مع الإعلانات، ومعلومات تشخيصية، وحسب اختياراتك،
  معرّف الإعلانات تبع الجهاز (على الآيفون بس إذا سمحت بالتتبّع).
- الأداة **ما بتستلم أبداً بياناتك المالية**: لا مبالغ ولا فئات ولا تجار ولا ملاحظات ولا رسائل. وما بنبعث أي كلمات
  مفتاحية أو روابط محتوى أو استهداف مخصص.
- الموافقة: أداة الموافقة من Google ‏(UMP) بتسألك وين ما القانون بيطلب (المنطقة الاقتصادية الأوروبية، بريطانيا،
  سويسرا وبعض الولايات الأمريكية). بتقدر تغيّر اختياراتك بأي وقت من المزيد ← الإعدادات ← الخصوصية والإعلانات. وعلى
  الآيفون بتقدر كمان تغيّر إذن التتبّع من إعدادات النظام.
- **نسخة الويب ما فيها إعلانات**، وما بتحمّل إشي من مواقع ثانية.

### الإشعارات
- التذكيرات بتنجدول على تلفونك (أو بالمتصفح على الويب) وما بتحتاج سيرفر.
- نسخ التطبيق اللي فيها إعلانات الأخبار بتستخدم Google Firebase Cloud Messaging: لما تشغّل الإشعارات، التطبيق بيسجّل
  رمز الجهاز وبيشترك بموضوع الإعلانات تبع لغتك. إطفاء الإشعارات بيلغي الاشتراك. ما بينبعث أي بيانات مالية.

### الأطراف الثالثة
| مين | وين | شو بيستلم | سياستهم |
|---|---|---|---|
| Google AdMob وأداة UMP | تطبيق أندرويد والآيفون | معلومات الجهاز، عنوان IP، التفاعل مع الإعلانات، معلومات تشخيصية، معرّف الإعلانات حسب اختياراتك | https://policies.google.com/privacy |
| Google Firebase Cloud Messaging | بس نسخ التطبيق اللي فيها إعلانات الأخبار، بعد ما تشغّل الإشعارات | رمز الجهاز، موضوع اللغة | https://firebase.google.com/support/privacy |
| استضافة الموقع | نسخة الويب | مثل أي موقع: متصفحك بينزّل ملفات وفرة، فالاستضافة بتشوف الطلب (عنوان IP، الوقت) | `<سياسة الاستضافة>` |

### حذف بياناتك
- المزيد ← الإعدادات ← حذف كل البيانات بيمسح كل بيانات وفرة على الجهاز (أو بالمتصفح). وحذف التطبيق، أو مسح بيانات
  الموقع بالمتصفح، بيعمل نفس الإشي.
- ما في حساب، فما في إشي ثاني لتحذفه. الملفات اللي صدّرتها أو شاركتها بتضل وين ما حطيتها.
- البيانات اللي بتستلمها Google بتخضع لسياسة Google؛ استخدم اختيارات الإعلانات فوق وأدوات Google نفسها.

### الأطفال
وفرة للكبار (18+) ومش موجّهة للأطفال.

### التغييرات
إذا تغيّرت هالسياسة، بننشر النسخة الجديدة هون وبالتطبيق وعلى صفحة المتجر، مع تاريخ سريان جديد.

---

## Network audit (engineering record, not part of the published policy)

Every network path each host can take, checked in code on 2026-12-09. Proof tests:
`tests/Wafra.UI.Tests/PrivacyClaimTests.cs` (and the CI web job runs the published-output check).

| Host | Network calls | Initiated by |
|---|---|---|
| **Wafra.Core** | None. No network API is referenced (metadata scan). It only builds a `https://wa.me/…` link string. | none |
| **Wafra.UI** (shared Razor UI) | None. No network API in C#/Razor/JS (metadata + source scan). It asks the host to open the `wa.me` link, share a file or schedule notifications. | user |
| **Wafra.Web** (Blazor WASM PWA) | Same-origin only: the browser downloads the app files from the static host; the service worker fetches and caches same-origin files. CSP `connect-src 'self'`, `frame-src 'none'`, no third-party script; no ads (DemoAdHost off). Storage: localStorage. Notifications: browser timers. `wa.me` opens in a new tab; file share through `navigator.share` / download. | browser load; user |
| **Wafra.App** (MAUI, Android/iOS) | 1. Google UMP: consent info update and form on app activation. 2. Google Mobile Ads SDK: initialization, banner requests, impressions and clicks, only after UMP allows ads. 3. Firebase Cloud Messaging: **only** in builds made with the Firebase config file (`WAFRA_FCM`; otherwise no Firebase code is compiled), auto-init off, and only after the user turns notifications on: token registration and topic `announcements-<lang>` subscribe/unsubscribe. Local notifications (Plugin.LocalNotification), SMS capture (`WAFRA_SMS` receiver, share target) and storage (SQLite) are on-device only. The BlazorWebView loads the UI from the app package. `wa.me` via Launcher/Browser and the share sheet are user actions. OS backup: Android `allowBackup="true"` (Google backup) and iCloud backup are the user's own account. | SDKs per consent; user |
| **Wafra.Mcp** (desktop, optional) | None by Wafra: the server talks only over local stdio to the MCP client that started it, and reads/writes the ledger file it is given. Data reaches whatever AI assistant the user connects, under that assistant's terms. | user |
| **app/** (JS prototype) | Only the offline service worker's same-origin fetch; no third-party origin except the `wa.me` link (checked by test). | browser load; user |

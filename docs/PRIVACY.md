# Wafra privacy policy | سياسة خصوصية وفرة

Store-ready text. Host it at the privacy-policy URL of Google Play and the App Store (for example
`https://<your-domain>/wafra/privacy.html`). Fill in the two owner fields marked `<…>` before publishing.

**One source (W69).** The English and Arabic policy below are copied VERBATIM from
`src/Wafra.UI/Resources/privacy-policy.en.md` and `privacy-policy.ar.md`, the same text the app shows under
**More → Your privacy → Read the full privacy policy**. Edit those two files, then paste them between the markers here;
`PrivacyClaimTests.DocsPrivacyMatchesTheInAppPolicy` fails if they differ. The in-app screen above the policy is a
SUMMARY whose lines are chosen by what the running build does (`HostPrivacyProfile`; strings in
`src/Wafra.UI/Services/LocStrings.Privacy.cs`). The store forms are in
[ADS.md → Store disclosures](ADS.md#store-disclosures-authoritative). **Change all of them together.**

- Effective date: 9 December 2026
- Publisher: `<owner name>`, contact: `<owner email>`

---

## English

<!-- policy:en:begin -->
**Wafra is a personal budget app for adults (18+). It has no account and no server for your data. Everything you enter is saved on your device: in the app's own storage (Android, iPhone and desktop apps) or in your browser's storage for the site (web version). We, the makers of Wafra, receive none of your financial data.**

### What stays on your device
- Every amount, wallet, budget, goal, debt, note and setting you enter.
- Bank SMS (Android direct version, iPhone via Shortcuts, or text you paste): the message is read on your device. Wafra keeps only the details it needs: bank, amount, currency, merchant, the card's last 4 digits, the balance the bank reports, the transaction reference, the date, and a one-way fingerprint used to spot duplicates. Wafra does not save the original SMS text in your data.
- Wafra's own code contains no analytics, no tracking and no crash reporting.

### What leaves your device only when you do it
- **Backup and CSV export:** a file you save or send wherever you choose.
- **Household share:** a file you send to your partner yourself (for example on WhatsApp). There is no sync server.
- **WhatsApp reminders:** opening WhatsApp passes the phone number and the reminder draft (name, amount, due date) to WhatsApp, or to your browser. You choose whether to send it.
- **Your device's own backups** (Google backup on Android, iCloud on iPhone, or your computer's backups), if you use them, can include Wafra's data in your own account. We cannot see them.
- **Optional desktop AI connector (Wafra MCP):** if you install it and connect it to an AI assistant, that assistant reads the ledger file you point it to and handles it under its provider's terms. It runs on your computer and talks to the assistant only through local input and output. Wafra itself sends nothing.

### Web version
- Like any website, the site's host sees ordinary request information when your browser loads Wafra's files: your IP address, the time and which app files load. Your entries are never part of those requests: links that open Wafra from a reminder carry only the destination screen and, when needed, a record ID, entry type or occurrence date, after the "#" of the address, which browsers do not send to the host.
- The web version shows no ads and loads nothing from other websites.

### Ads (Android and iPhone app)
- The free app shows one Google AdMob banner. To show and measure ads, Google's Mobile Ads SDK receives device information such as the IP address (from which an approximate location is derived), ad interactions, diagnostics and, depending on your choices, the device advertising ID (on iPhone only if you allow tracking).
- The SDK never receives your financial data: no amounts, categories, merchants, notes or SMS. No keywords, content URL or custom targeting are ever sent.
- Consent: Google's consent tool (UMP) asks where the law requires it (for example in the EEA, the UK and Switzerland). To review the choices available to you, open More → Settings → Privacy & ads. On iPhone you can also change the tracking permission in the system Settings.

### Notifications
- Reminders depend on where you use Wafra. Android and iPhone app: the phone's own system schedules and shows them. Web version: your browser shows them only while Wafra is open (a reminder that came due while it was closed is shown once when you open it again). Desktop app: no reminders. No server is involved.
- App versions that include news announcements use Google Firebase Cloud Messaging. When your phone allows notifications and at least one reminder is on, the app registers a device token and subscribes to the announcement topic for your language. Turning reminders off starts unsubscribing and deleting that token; if you are offline, this finishes later, once the app runs online again. No financial data is sent.

### Third parties
- **Google AdMob (Mobile Ads SDK) and Google UMP**, in the Android and iPhone app: device information, IP address, ad interactions, diagnostics and the advertising ID according to your choices. Google's privacy policy: policies.google.com/privacy.
- **Google Firebase Cloud Messaging**, only in app versions with news announcements and only while reminders are on: a device token and your language topic. Firebase privacy: firebase.google.com/support/privacy.
- **The web host**, for the web version only: ordinary request information, as described above.

### Deleting your data
- More → Settings → Delete all data erases the data Wafra stored on this device or in this browser: your ledger, its recovery copies, unsaved drafts, temporary share files and scheduled reminders. If the deletion is interrupted after it started, Wafra tells you and finishes it the next time it starts; if it cannot start, nothing is deleted and Wafra tells you. If news announcements were on, it also removes the Firebase registration (later, if you are offline).
- It does not touch files you exported or shared, or your device's own or cloud backups.
- Uninstalling the Android or iPhone app, or clearing the site's data in your browser, also erases Wafra's data from the device.
- There is no account, so there is nothing else to delete. Data received by Google is governed by Google; use the choices above and Google's own controls.

### Children
Wafra is for adults (18+) and is not directed at children.

### Changes
If this policy changes, the new version is published in the app, on the store page and at the privacy policy address, with a new effective date.
<!-- policy:en:end -->

---

## العربية

<!-- policy:ar:begin -->
**وفرة تطبيق ميزانية شخصية للكبار (18+). ما فيه حساب، وما عنّا سيرفر لبياناتك. كل إشي بتدخله بينحفظ على جهازك: بتخزين التطبيق نفسه (تطبيق أندرويد والآيفون والكمبيوتر) أو بتخزين متصفحك لهالموقع (نسخة الويب). إحنا، صانعي وفرة، ما بيوصلنا أي إشي من بياناتك المالية.**

### شو بيضل على جهازك
- كل مبلغ ومحفظة وميزانية وهدف ودين وملاحظة وإعداد بتدخله.
- رسائل البنك (نسخة أندرويد المباشرة، الآيفون عن طريق الاختصارات، أو نص بتلصقه): الرسالة بتنقرأ على جهازك. وفرة بتحتفظ بس بالتفاصيل اللي بتلزمها: البنك، المبلغ، العملة، التاجر، آخر 4 أرقام من البطاقة، الرصيد اللي بيذكره البنك، رقم مرجع الحركة، التاريخ، وبصمة باتجاه واحد لكشف التكرار. وفرة ما بتحفظ نص الرسالة الأصلي ضمن بياناتك.
- كود وفرة نفسه ما فيه تحليلات ولا تتبّع ولا تقارير أعطال.

### شو بيطلع من جهازك بس لما إنت تعمل هيك
- **النسخة الاحتياطية وتصدير CSV:** ملف إنت بتحفظه أو بتبعثه وين ما بدك.
- **مشاركة البيت:** ملف إنت بتبعثه لشريكك بنفسك (مثلاً على واتساب). ما في سيرفر مزامنة.
- **تذكيرات واتساب:** فتح واتساب بيعطي رقم التلفون ومسودة التذكير (الاسم، المبلغ، تاريخ الاستحقاق) لواتساب، أو لمتصفحك. إنت بتقرر إذا بدك تبعثها.
- **النسخ الاحتياطي تبع جهازك** (نسخ Google على أندرويد، iCloud على الآيفون، أو نسخ كمبيوترك)، إذا بتستخدمه، ممكن يشمل بيانات وفرة بحسابك إنت. إحنا ما منشوفها.
- **موصّل الذكاء الاصطناعي الاختياري على الكمبيوتر (Wafra MCP):** إذا نزّلته ووصلته بمساعد ذكاء اصطناعي، المساعد بيقرأ ملف السجل اللي بتحدده وبيتعامل معه حسب شروط مزوّده. بيشتغل على كمبيوترك وبيحكي مع المساعد بس عن طريق الإدخال والإخراج المحلي. وفرة نفسها ما بتبعث إشي.

### نسخة الويب
- مثل أي موقع، الاستضافة بتشوف معلومات الطلب العادية لما متصفحك يحمّل ملفات وفرة: عنوان IP، الوقت، وأي ملفات من التطبيق انحمّلت. إدخالاتك ما بتكون أبداً جزء من هالطلبات: الروابط اللي بتفتح وفرة من تذكير بتحمل بس الشاشة المطلوبة، ولما يلزم، رقم تعريف السجل أو نوع الإدخال أو تاريخ الاستحقاق، بعد علامة "#" بالعنوان، واللي المتصفحات ما بتبعثها للاستضافة.
- نسخة الويب ما فيها إعلانات، وما بتحمّل إشي من مواقع ثانية.

### الإعلانات (تطبيق أندرويد والآيفون)
- التطبيق المجاني بيعرض إعلان واحد من Google AdMob. عشان يعرض الإعلانات ويقيسها، أداة إعلانات Google بتستلم معلومات عن الجهاز مثل عنوان IP (ومنه بينعرف الموقع التقريبي)، والتفاعل مع الإعلانات، ومعلومات تشخيصية، وحسب اختياراتك، معرّف الإعلانات تبع الجهاز (على الآيفون بس إذا سمحت بالتتبّع).
- الأداة ما بتستلم أبداً بياناتك المالية: لا مبالغ ولا فئات ولا تجار ولا ملاحظات ولا رسائل. وما بنبعث أي كلمات مفتاحية أو روابط محتوى أو استهداف مخصص.
- الموافقة: أداة الموافقة من Google ‏(UMP) بتسألك وين ما القانون بيطلب (مثلاً بالمنطقة الاقتصادية الأوروبية وبريطانيا وسويسرا). لتراجع الاختيارات المتاحة إلك، افتح المزيد ← الإعدادات ← الخصوصية والإعلانات. وعلى الآيفون بتقدر كمان تغيّر إذن التتبّع من إعدادات النظام.

### الإشعارات
- التذكيرات بتعتمد على وين بتستخدم وفرة. تطبيق أندرويد والآيفون: نظام التلفون نفسه بيجدولها وبيعرضها. نسخة الويب: متصفحك بيعرضها بس وقت ما تكون وفرة مفتوحة (التذكير اللي إجا وقته وهي مسكّرة بينعرض مرة وحدة لما تفتحها). تطبيق الكمبيوتر: ما في تذكيرات. ما في أي سيرفر بالموضوع.
- نسخ التطبيق اللي فيها إعلانات الأخبار بتستخدم Google Firebase Cloud Messaging. لما تلفونك يسمح بالإشعارات ويكون في تذكير واحد على الأقل شغّال، التطبيق بيسجّل رمز الجهاز وبيشترك بموضوع الإعلانات تبع لغتك. إطفاء التذكيرات بيبلّش يلغي الاشتراك ويحذف الرمز؛ إذا كنت بدون إنترنت، بيكمل بعدين لما يشتغل التطبيق وهو متصل. ما بينبعث أي بيانات مالية.

### الأطراف الثالثة
- **Google AdMob وأداة UMP**، بتطبيق أندرويد والآيفون: معلومات الجهاز، عنوان IP، التفاعل مع الإعلانات، معلومات تشخيصية، ومعرّف الإعلانات حسب اختياراتك. سياسة خصوصية Google: policies.google.com/privacy.
- **Google Firebase Cloud Messaging**، بس بنسخ التطبيق اللي فيها إعلانات الأخبار وبس وقت ما التذكيرات شغّالة: رمز الجهاز وموضوع لغتك. خصوصية Firebase: firebase.google.com/support/privacy.
- **استضافة الموقع**، لنسخة الويب بس: معلومات الطلب العادية، مثل ما انشرح فوق.

### حذف بياناتك
- المزيد ← الإعدادات ← حذف كل البيانات بيمسح البيانات اللي خزّنتها وفرة على هذا الجهاز أو بهذا المتصفح: سجلّك، ونسخ الاسترجاع تبعه، والمسودات غير المحفوظة، وملفات المشاركة المؤقتة، والتذكيرات المجدولة. إذا انقطع الحذف بعد ما بلّش، وفرة بتخبرك وبتكمّله أول ما تشتغل المرة الجاية؛ وإذا ما قدر يبلّش، ما بينحذف إشي ووفرة بتخبرك. وإذا كانت إعلانات الأخبار شغّالة، كمان بيشيل التسجيل عند Firebase (بعدين، إذا كنت بدون إنترنت).
- ما بيلمس الملفات اللي صدّرتها أو شاركتها، ولا النسخ الاحتياطي تبع جهازك أو السحابة.
- حذف تطبيق أندرويد أو الآيفون، أو مسح بيانات الموقع من متصفحك، كمان بيمسح بيانات وفرة من الجهاز.
- ما في حساب، فما في إشي ثاني لتحذفه. البيانات اللي بتستلمها Google بتخضع لسياسة Google؛ استخدم الاختيارات فوق وأدوات Google نفسها.

### الأطفال
وفرة للكبار (18+) ومش موجّهة للأطفال.

### التغييرات
إذا تغيّرت هالسياسة، بننشر النسخة الجديدة بالتطبيق وعلى صفحة المتجر وعلى عنوان سياسة الخصوصية، مع تاريخ سريان جديد.
<!-- policy:ar:end -->

---

## Network audit (engineering record, not part of the published policy)

Every network path each host can take, checked in code on 2026-12-09. Proof tests:
`tests/Wafra.UI.Tests/PrivacyClaimTests.cs` (and the CI web job runs the published-output check).

| Host | Network calls | Initiated by |
|---|---|---|
| **Wafra.Core** | None. No network API is referenced (metadata scan). It only builds a `https://wa.me/…` link string. | none |
| **Wafra.UI** (shared Razor UI) | None. No network API in C#/Razor/JS (metadata + source scan). It asks the host to open the `wa.me` link, share a file or schedule notifications. | user |
| **Wafra.Web** (Blazor WASM PWA) | Same-origin only: the browser downloads the app files from the static host (which sees ordinary request info: IP, time, files); a reminder tap opens `./#link=…` (fragment, never sent; only allowlisted screen links, `WebLaunchLink`, W65); the service worker fetches and caches same-origin files. CSP `connect-src 'self'`, `frame-src 'none'`, no third-party script; no ads (DemoAdHost off). Storage: localStorage. Notifications: browser timers. `wa.me` opens in a new tab; file share through `navigator.share` / download. | browser load; user |
| **Wafra.App** (MAUI, Android/iOS) | 1. Google UMP: consent info update and form on app activation. 2. Google Mobile Ads SDK: initialization, banner requests, impressions and clicks, only after UMP allows ads. 3. Firebase Cloud Messaging: **only** in builds made with the Firebase config file (`WAFRA_FCM`; otherwise no Firebase code is compiled), auto-init off, and only when the OS notification permission is granted AND the reminder plan is non-empty: token registration and topic `announcements-<lang>` subscribe. Reminders off (or Delete all data) starts unsubscribe + token deletion; offline, a persisted flag finishes it on a later start. Local notifications (Plugin.LocalNotification), SMS capture (`WAFRA_SMS` receiver, share target) and storage (SQLite) are on-device only. The BlazorWebView loads the UI from the app package. `wa.me` via Launcher/Browser and the share sheet are user actions. OS backup: Android `allowBackup="true"` (Google backup) and iCloud backup are the user's own account. | SDKs per consent; user |
| **Wafra.Mcp** (desktop, optional) | None by Wafra: the server talks only over local stdio to the MCP client that started it, and reads/writes the ledger file it is given. Data reaches whatever AI assistant the user connects, under that assistant's terms. | user |
| **app/** (JS prototype) | Only the offline service worker's same-origin fetch; no third-party origin except the `wa.me` link (checked by test). | browser load; user |

**Delete all data (W64)** purges, before writing the fresh ledger: Web = every `wafra.*` / `wafra-store:*` localStorage key
(ledger, `.unsaved`, `.corrupt.*`, `wafra.notif.v1`) + reminder timers (all open tabs) + shown reminders (`WebDeviceDataPurge`);
App = `wafra.db3` + `-wal`/`-shm`/`-journal` + `wafra.db3.corrupt-*`, `Cache/share/`, `sms-allowlist.json(.tmp)`, all
scheduled/shown local notifications, FCM unsubscribe + token delete (`MauiDeviceDataPurge`). Not touched: exported or
shared files, OS/cloud backups. Tests: `tests/Wafra.Host.Tests/DeleteAllDataPurgeTests.cs`, `PrivacyClaimTests`.

**Review 15 (W70-W73).** Every ledger has a generation ID next to its revision (SQLite `generation` column, web envelope
`"gen"`; ledgers stored earlier read as `legacy`); a new ledger gets a new one and every save must match generation AND
revision, so a stale tab or headless SMS writer can never save a deleted ledger back. The purge runs in the order of
`StagedDeviceDataPurge`: a "deletion in progress" marker (`wafra-purge.pending` file / `wafra.purge.pending` key) is
written first, then the ledger is deleted, then every other copy; a failed cleanup step keeps the marker, the UI shows the
fresh ledger and says the cleanup finishes on the next start, and AppState resumes it before loading. Web reminders: a
BroadcastChannel message makes other open tabs drop their timers and plain notifications, timers re-check the ledger
generation before showing, and a notification that cannot be closed fails the cleanup (reported, retried). SMS: the
allowlist cache and its `.tmp` are deleted under the writer's lock. Tests: `tests/Wafra.Host.Tests/Review15Tests.cs`,
`DeleteAllDataTests` (UI tests), `tests/wafra-web.test.mjs`.

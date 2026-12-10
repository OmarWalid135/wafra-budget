**Wafra is a personal budget app for adults (18+). It has no account and no server for your data. Everything you enter is saved on your device: in the app's own storage (Android, iPhone and desktop apps) or in your browser's storage for the site (web version). We, the makers of Wafra, receive none of your financial data.**

### What stays on your device
- Every amount, wallet, budget, goal, debt, note and setting you enter.
- Bank SMS (Android direct version, iPhone via Shortcuts, or text you paste): the message is read on your device. Wafra keeps only the details it needs: bank, amount, currency, merchant, the card's last 4 digits, the balance the bank reports, the transaction reference, the date, and a one-way fingerprint used to spot duplicates. Wafra does not save the original SMS text in your data.
- Wafra's own code contains no analytics, no tracking and no crash reporting.

### What leaves your device only when you do it
- **Backup and CSV export:** a file you save or send wherever you choose.
- **Household share:** a file you send to your partner yourself (for example on WhatsApp).
- **Live household sync (optional, Android and iPhone apps only, off until you start it):** Wafra encrypts your ledger on your phone (AES-256-GCM) and stores only that encrypted copy in Google Firebase (Cloud Firestore), so your partner's phone can merge it. The key exists only in the invite link you send your partner; it is never sent to Firebase or to us, so neither we nor Google can read your entries. Firebase does see: a random anonymous sign-in ID for each phone, a household ID derived from the key, the size and time of each upload, and your IP address (Google's terms apply). "Stop syncing on this phone" deletes this phone's copy from Firebase. Anyone who has the invite link can read and change the shared budget, so keep it private.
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

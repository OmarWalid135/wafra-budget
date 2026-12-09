# Wafra | وفرة: Household Money Manager PWA (Product Spec v2)

> **v2 (owner request, 2026-12-08) SUPERSEDES v1 where they conflict. See "v2 ADDENDUM" at the bottom: wallets, shared household, friends' loans, assets (gold/houses), daily vs. monthly expenses, installment loans, goal tracking, and the "must-use" daily value.**

**Owner decision (2026-12-08):** build a personal budget app (expenses, budgets, goals, savings).
**Board note (CEO + ChatGPT BA):** the estimated chance of $100/month in 90 days is <5%. The design goal is therefore to **minimize daily effort** (the #1 churn cause) and keep **cost at $0**.

## Hard constraints
- **$0 cost.** Static files only, no backend, no paid APIs, no build step, no npm dependencies at runtime. Hosting: AWS S3 + CloudFront (free tier). An on-prem DB is allowed later; there's no server in v1.
- **Offline-first PWA.** Installable on Android/iOS from the browser. All data in `localStorage` on the device.
- **Bilingual Arabic (RTL) / English.** Default Arabic. Default currency **JOD** (3 decimals); the user can switch to USD/EGP/SAR/AED (2 decimals).
- **Low daily effort:** adding an expense takes **≤ 3 taps** (amount → category → save). Recurring items post automatically.
- Vanilla HTML/CSS/JS (ES2019). No frameworks. Must work when opened via `http://localhost`.

## File layout (repo root)
```
app/index.html          UI shell (all screens, bottom tab bar)
app/styles.css          mobile-first styles, RTL-aware (logical properties)
app/i18n.js             window.I18N = { en: {...}, ar: {...} }  key → string
app/core.js             pure domain logic (UMD: window.Core / module.exports). NO DOM.
app/app.js              UI controller: renders screens, calls Core, persists state
app/sw.js               service worker: cache-first app shell (versioned cache)
app/manifest.webmanifest
app/icon.svg            simple app icon (also used for maskable)
tests/core.test.js      node tests, zero deps: `node tests/core.test.js`
tools/gen-pro-code.js   legacy JS-prototype Pro code generator (Pro is retired; kept only for the prototype's tests)
docs/                   README-level docs (see the Docs section)
```

## Data model (state object, persisted as JSON under localStorage key `wafra.v1`)
```js
{
  version: 1,
  settings: { lang: 'ar'|'en', currency: 'JOD', proCode: '' , onboarded: false },
  categories: [ { id, type: 'expense'|'income', name: {en, ar}, icon: '🍔', budget: number /*monthly, 0 = none*/ , archived: false } ],
  tx:        [ { id, type: 'expense'|'income', amount, catId, note, date: 'YYYY-MM-DD', recurringId?: id, created: ISO } ],
  recurring: [ { id, type, amount, catId, note, freq: 'monthly'|'weekly', day /*1-28 for monthly, 0-6 for weekly*/, nextDate: 'YYYY-MM-DD', active: true } ],
  goals:     [ { id, name, icon, target, deadline?: 'YYYY-MM-DD', created: ISO, archived: false } ],
  goalTx:    [ { id, goalId, amount /* + deposit, - withdraw */, date, note } ]
}
```
Amounts are numbers rounded to the currency's decimals. All ids come from `Core.uid()`.

## Core API contract (`app/core.js`), the ONLY interface app.js uses for logic
All functions are pure, or mutate the `state` passed in and return the result. Invalid input → `throw new Core.DomainError(code)`, where `code` is an i18n key such as `err_amount`.

| Function | Behavior |
|---|---|
| `uid()` | unique string id |
| `todayISO(date?)`, `addDays(iso,n)`, `addMonths(iso,n)` | local-date helpers (no TZ bugs: never use toISOString for dates) |
| `round(n, currency)` | round to 3 dp for JOD/KWD/BHD/OMR, else 2 dp |
| `defaultState(lang)` | state with default categories (expense: Food 🍔, Transport 🚗, Bills 💡, Rent 🏠, Shopping 🛍️, Health 💊, Family 👨‍👩‍👧, Entertainment 🎉, Other 📦; income: Salary 💼, Side income 💵, Gift 🎁), names in en+ar |
| `addTx(state, {id?, type, amount, catId, note?, date?})` | validate amount>0, category exists and matches type; **idempotent on id** (same id twice → returns null, no duplicate). Returns tx |
| `updateTx(state, id, patch)` / `deleteTx(state, id)` | edit/remove |
| `monthRange(iso)` | `{from, to}` first/last day of that calendar month |
| `monthSummary(state, iso)` | `{income, expense, net, byCategory: [{catId, spent, budget, pct}], totalBudget, budgetLeft}` for the month containing iso; sorted by spent desc |
| `safeToSpendToday(state, iso)` | `max(0, (totalBudget − expenseSoFar) / daysLeftInclToday)`; if totalBudget = 0, use `(income − expense) / daysLeft`; never negative |
| `quickPicks(state, n=6)` | top n `{type, catId, amount}` combos by frequency in the last 60 days (ties → most recent) for one-tap repeat |
| `addRecurring(state, {...})` / `updateRecurring` / `deleteRecurring` | `nextDate` computed as the next occurrence ≥ today |
| `postDueRecurring(state, todayIso)` | for each active recurring with nextDate ≤ today, post txs for **every missed occurrence** (catch-up) with deterministic ids `rec_<recurringId>_<date>` (so running twice never duplicates), then advance nextDate. Returns the array of posted txs |
| `addGoal(state, {...})`, `contribute(state, goalId, amount, date?)` (negative = withdraw; cannot go below 0) | |
| `goalProgress(state, goalId, todayIso)` | `{saved, target, pct, remaining, monthsLeft, monthlyNeeded}` (monthlyNeeded = remaining / max(1, monthsLeft); null if no deadline) |
| `limits` | every value is `Infinity`: Wafra is free and ad-supported, so nothing is limited (see Business model). The prototype's legacy `isPro`/`validateProCode` remain only for its own tests and gate nothing |
| `exportJSON(state)` / `importJSON(state, json)` | backup `{app:'wafra', version:1, exported, state}`; import **merges by id** (restoring twice never duplicates) |
| `toCSV(state, fromIso?, toIso?)` | `date,type,category,amount,note` (available to everyone) |
| `loadDemo(state, todayIso)` | realistic 2 months of demo data for a Jordanian user (salary 650 JOD, rent 250, groceries, transport, a "Laptop" goal 600 JOD, a "Emergency fund" goal, recurring salary/rent/internet) |

## Screens (bottom tab bar, 4 tabs + floating "+" button)
1. **Home | الرئيسية**: month header (‹ month ›), big "Safe to spend today", income/expense/net cards, top category budget bars (green <80%, amber 80–100%, red >100%), the last 5 transactions.
2. **Transactions | الحركات**: list grouped by day for the selected month, filter by category, tap to edit/delete.
3. **Goals | الأهداف**: goal cards with a progress ring/bar, "monthly needed", add/withdraw buttons, a new-goal form.
4. **More | المزيد**: Budgets (set a monthly budget per category), Recurring (list/add), Insights (category breakdown vs. last month), Settings (language, currency, backup export/import, CSV export, load demo, reset all with typed confirmation, not `confirm()`).
- **"+" Quick Add sheet:** expense/income toggle; a big numeric keypad (or a numeric input with `inputmode="decimal"`); a category grid (one tap); optional note/date; Save. Above it, **Quick picks** chips (one tap = add immediately, with an Undo toast).
- **First run:** onboarding (language → currency → optional monthly salary amount, which creates the salary recurring → done).
- **Never use `alert`/`confirm`/`prompt`.** Use in-app toasts and sheets.

## Business model (owner, 2026-12-09)
- **Wafra is 100% free and ad-supported.** Every feature is available to everyone, with no count limits: wallets, recurring items, household members, goals, debts, assets and CSV export are unlimited.
- **Revenue:** one Google banner ad at the bottom of the screen: AdMob in the Android/iOS apps, AdSense on the web. No interstitials or rewarded ads.
- **No in-app purchases, no subscriptions, no Pro tier, no unlock codes.** (The earlier "Wafra Pro, 3 JOD one-time" model is retired; old backups that still contain Pro fields load normally and the fields are ignored.)

## Ads and privacy
- **No financial data is ever sent to the ad SDK.** Amounts, categories, merchants, wallet names, notes, SMS fields and household names never become ad targeting keys, custom parameters, analytics events or anything else the ad SDK can read. The banner is requested with no app-specific content.
- **Consent through Google UMP** (User Messaging Platform): the consent form is shown where required (EEA/UK/Switzerland, US state laws) before personalized ads; the choice can be changed later from Settings.
- **Non-personalized ads until consent:** until the user consents (and wherever consent is declined or not obtainable), ads are requested as non-personalized (`npa=1` / limited-ads mode).
- The ledger itself stays on the device (SQLite / browser storage), as before. Ads never block a screen, the keypad or a save.

## Docs (`docs/`)
- `README.md` (root): what it is, screenshots placeholder, run locally (`python -m http.server 8080` in `app/`), test command, structure.
- `docs/PRD.md`: problem, persona (Jordanian salaried 22–40), user stories with acceptance criteria, metrics (D7 retention, tx/day), and **the honest business case** (free and ad-supported: revenue depends on daily active users and banner impressions; see Business model).
- `docs/USER-GUIDE.md`: bilingual (Arabic then English).
- `docs/DEMO-SCRIPT.md`: a 3-minute demo, click by click.
- `docs/DEPLOY-AWS.md`: S3 private bucket + CloudFront OAC + HTTPS default domain, cache headers (sw.js no-cache), free-tier limits, the cost risk after 12 months (S3 is pennies, CloudFront 1 TB/month is always free).
- `docs/ARCHITECTURE.md`: modules, data flow, offline strategy, future sync to the on-prem DB.

## Quality bar
- `node tests/core.test.js` passes with ≥ 20 assertions covering every API row above.
- No console errors. Works at a 360px width. RTL is correct in Arabic. Touch targets ≥ 44px.
- Money display: `Intl.NumberFormat` with the currency; Arabic UI uses Latin digits for clarity.

---

# v2 ADDENDUM (supersedes v1 where they conflict)

## Product principle: "MUST-USE from the user's view"
The user must feel they **lose something if they don't open Wafra today**. Every release is judged on this. The pillars:
1. **"Today" briefing on open (Home top):** safe-to-spend today; bills/installments due in the next 7 days ("Rent 250 JOD in 3 days"); friends' debts due or overdue; budget alerts (>80%); goal status (behind or on track); recurring items auto-posted today. Max 5 items, most urgent first. This replaces push notifications ($0, no server).
2. **One true picture of my money: Net Worth.** All wallets (bank, cash, e-wallet) + assets (gold, houses, cars) + goal savings + money friends owe me − money I owe − remaining loan balances.
3. **Zero-effort entries:** 3-tap add, quick picks, and recurring auto-posting (rent, salary, installments, subscriptions, auto goal savings).
4. **Household:** husband and wife see one shared picture ("who paid").
5. **Never forget a loan:** friends' loans with a one-tap WhatsApp reminder (`https://wa.me/?text=` prefilled, free).

## New/changed data (state.version = 2; core must migrate v1 → v2 on load)
```js
settings: { ..., members: [{id, name}], currentMemberId, goldPrices: {24: number, 21: number, 18: number} /* JOD per gram, user-updated */, goldPricesUpdated: 'YYYY-MM-DD' }
wallets:  [ { id, name, kind: 'cash'|'bank'|'ewallet'|'card', openingBalance, icon, archived:false } ]   // default: Cash 💵, Bank 🏦
tx:       [ { ..., walletId, memberId?, type: 'expense'|'income'|'transfer', toWalletId? /* transfer only, catId null */ } ]
categories: [ { ..., kind: 'daily'|'monthly' } ]   // add defaults: Fast food 🍟 (daily), Coffee ☕ (daily), Groceries 🛒 (daily), Loan installment 🏦 (monthly), Subscriptions 📺 (monthly), Rent=monthly, Bills=monthly
recurring: [ { ..., walletId, kind?: 'tx'|'goal', goalId?, remainingCount?: number|null /* null = forever; installments decrement, stop at 0 */, loanId? } ]
goals:    [ { ..., walletId?, autoMonthly?: number /* creates a goal-recurring */ } ]
goalTx:   [ { ..., walletId? /* deposit takes money out of that wallet, withdraw returns it */ } ]
debts:    [ { id, person, phone?, direction: 'lent'|'borrowed', amount, date, dueDate?, note, walletId?, closed:false } ]   // lent = friend owes me
debtPayments: [ { id, debtId, amount, date, walletId? } ]
loans:    [ { id, name /* e.g. Car loan */, lender, monthlyPayment, totalMonths, startDate, walletId, catId, recurringId } ]  // installment liability
assets:   [ { id, kind: 'gold'|'property'|'vehicle'|'other', name, grams?, karat?: 24|21|18, value? /* property/vehicle/other: user-estimated current value */, purchaseValue?, date, note } ]
```

## New Core API (in addition to v1; same rules: pure, DomainError codes, idempotent ids)
| Function | Behavior |
|---|---|
| `migrate(state)` | v1 → v2: add wallets (Cash, Bank), set every tx.walletId = Cash, add members [{Me}], new default categories, empty debts/assets/loans. Idempotent |
| `addWallet / updateWallet / archiveWallet` | |
| `walletBalance(state, walletId, asOfIso?)` | opening + income − expense − transfers out + transfers in − goal deposits + goal withdrawals − debt lent + debt repayments received + debt borrowed − debt repayments paid (only rows with that walletId) |
| `addTransfer(state, {fromWalletId, toWalletId, amount, date})` | type 'transfer'; excluded from income/expense and budgets |
| `monthSummary` (changed) | excludes transfers; adds `daily: {spent}`, `monthly: {spent}` by category.kind; adds `byMember: [{memberId, spent}]` |
| `addDebt`, `payDebt(state, debtId, amount, date, walletId)`, `debtOutstanding(state, debtId)`, `debtsSummary(state)` → `{owedToMe, iOwe, overdue: [...]}`; auto-close at 0; overpay → `err_overpay` | |
| `whatsAppReminder(state, debtId, lang)` | returns a `https://wa.me/<digits or empty>?text=<encoded polite AR/EN message with amount and due date>` |
| `addAsset / updateAsset / deleteAsset`, `assetValue(state, asset)` | gold = grams × goldPrices[karat]; others = value |
| `setGoldPrices(state, {24,21,18}, date)` | |
| `addInstallmentLoan(state, {name, lender, monthlyPayment, totalMonths, startDate, walletId})` | creates loan + monthly recurring (category Loan installment, remainingCount = totalMonths); `loanRemaining(state, loanId)` = monthlyPayment × remaining unposted installments |
| `postDueRecurring` (changed) | respects remainingCount (decrement, deactivate at 0) and kind 'goal' (posts goalTx instead of tx); still deterministic ids, no duplicates |
| `goalProgress` (changed) | adds `status: 'done'|'on_track'|'behind'|'no_deadline'` (behind if saved < target × elapsed/total time − 5%), `expectedByNow`, `milestone` (highest of 25/50/75/100 reached) |
| `netWorth(state, iso)` | `{wallets, assets, goals, receivables, payables, loans, total}` |
| `todayBriefing(state, iso, lang?)` | up to 5 items `{kind: 'safe'|'bill'|'debt'|'budget'|'goal'|'posted', severity: 'high'|'med'|'low', titleKey, params}` sorted by severity, then date. Bills = recurring expenses due within 7 days |
| `mergeHousehold(state, json)` | = importJSON merge by id, also merges members/wallets/debts/assets/loans/goals; **this is v2's household sync** (partner exports → sends on WhatsApp → the other imports; merge is idempotent) |
| `loadDemo` (changed) | demo for a married couple in Amman: members Omar & Sara; wallets Cash, Arab Bank, CliQ wallet; salary; rent 250; car loan 180×48; fast food/coffee dailies; a friend Ahmad owes 50 JOD (overdue); I owe Khaled 20; gold 30g 21k; apartment valued at 60,000; goals Laptop 600 (behind), Hajj/Umrah fund, Emergency fund with autoMonthly 50 |

## Household sharing roadmap
- **v2 (now, $0):** members + "who paid" on every tx; sync by exporting/importing a household file (merge by id, idempotent). Clearly labeled "Share with partner".
- **v3 (later, still $0 on AWS always-free):** API on Lambda Function URL + DynamoDB (always-free 25 GB) keyed by household code, last-write-wins per record id (records are immutable or versioned). Design only in docs/ARCHITECTURE.md; no server code in v2.

## Screens (v2): 5 tabs + "+"
1. **Home:** Today briefing → Net worth chip → safe-to-spend → month cards → **Daily vs. Monthly** spending split → budget bars → recent tx.
2. **Transactions:** filter by wallet/member/category; transfers shown distinctly.
3. **Wallets | المحافظ:** wallet balances (bank/cash/e-wallet) + transfer; **Assets** (gold with grams/karat, gold price update, houses/cars); **Debts** (owed to me / I owe, pay, WhatsApp remind); **Loans** (installments left, remaining balance); Net worth breakdown.
4. **Goals:** progress, status badge (on track/behind), expected by now, monthly needed, auto-monthly, deposit/withdraw from a wallet, milestone toasts at 25/50/75/100%.
5. **More:** Budgets, Recurring, Insights, Household (members, current member, Share with partner = export / Import partner file), Settings.
- Quick Add: + wallet selector (remembers last) + member (defaults to current) + type toggle Expense/Income/Transfer.

## Limits
None. Pro and the free-tier limits were removed (owner, 2026-12-09): see Business model.

## "Like the OS Calculator" (owner request): UX north star
Wafra must feel like the phone's built-in calculator: **instant, always ready, no friction.**
- **Quick Add = calculator keypad:** a full-width 4×5 grid of big keys (7 8 9 ÷ / 4 5 6 × / 1 2 3 − / . 0 ⌫ + / C = and Save), a large right-aligned display (LTR digits even in Arabic), and a live result. The user can type `3.5+2.25` or `12×3`. Core must expose `evalExpr(str)`: a safe parser for + − × ÷ and decimals, with operator precedence and **no `eval`/`Function`**; it returns a number or throws `err_expr`.
- Below the keypad: a one-row horizontal scroll of category chips (the last-used first), with wallet/member as small chips. **Save = 3 taps total** (digits → category → Save). Hardware-keyboard digits work on desktop.
- **Launch to add:** the manifest has a `shortcuts` entry "Add expense" (`./?add=1`), and when `?add=1` is present the app opens directly into the keypad. A setting "Open app on keypad" (default ON) makes every launch open the keypad first; closing it shows Home with the Today briefing.
- Haptic feedback via `navigator.vibrate(10)` where available; key press visual feedback; no animations > 150ms. Target: first paint < 1s, keypad interactive immediately.

## Platforms (owner requirement): iOS, Android, Website, one codebase, $0
| Platform | Delivery | Cost |
|---|---|---|
| Website | The PWA in `app/`, hosted on the owner's AWS server | $0 |
| Android | (a) PWA install from Chrome; (b) a **native APK** wrapping `app/` with **Capacitor** (`com.wafra.app`), built by **GitHub Actions** (ubuntu runner, no local SDK) and published as a workflow artifact for sideloading. Google Play listing ($25) is the owner's later decision. | $0 |
| iOS | PWA via Safari → Share → Add to Home Screen (standalone, offline). Requires `apple-touch-icon` (180×180 PNG), `apple-mobile-web-app-capable`, `apple-mobile-web-app-status-bar-style`, `apple-mobile-web-app-title`, and safe-area insets (`env(safe-area-inset-*)`, `viewport-fit=cover`). App Store needs $99/year + a Mac, so it's **out of scope under $0**; the Capacitor `ios/` project can be added later. | $0 |
Rules: the web app must not depend on Capacitor APIs (plain web APIs only); the native shell just loads `app/` from local assets (`webDir: "app"`). No secrets or signing keys in the repo; debug APK only (an unsigned release or keystore comes later, via GitHub Secrets set by the owner).

---

# v3 PLATFORM DECISION (owner, 2026-12-08): .NET MAUI + Blazor, C#
The owner has a Mac, an Apple Developer account and a Google Play Console account, so we ship **real store apps**. **The production codebase is C# / .NET 10.** The vanilla-JS app in `app/` becomes the **clickable prototype and UX reference**; `app/core.js` + `tests/core.test.js` (261 assertions) are the **behavioral reference** the C# core must match.

## Solution `Wafra.slnx`
| Project | Type | Role |
|---|---|---|
| `src/Wafra.Core` | classlib net10.0 | Domain: models + `WafraService` (port of core.js, 1:1 semantics, PascalCase). Money as **`decimal`** rounded per currency (JOD 3 dp). No UI, no I/O. Persistence through the `IWafraStore` interface (defined here). |
| `src/Wafra.UI` | Razor Class Library | ALL screens/components (Home + Today briefing, Transactions, Wallets/Assets/Debts/Loans, Goals, More/Household/Settings, the **calculator keypad** Quick Add, onboarding). CSS in `wwwroot` (start from `app/styles.css`). i18n AR/EN via a simple `Loc` service with dictionaries (start from `app/i18n.js`), RTL via `dir` on the root. |
| `src/Wafra.App` | MAUI Blazor Hybrid | Android, iOS, MacCatalyst, Windows. `IWafraStore` = **SQLite** (`sqlite-net-pcl`) in `FileSystem.AppDataDirectory`. App id `com.wafra.app`. Haptics via MAUI `HapticFeedback`. File share for "Share with partner" via MAUI `Share` API. |
| `src/Wafra.Web` | Blazor WebAssembly PWA | Website, static files, offline (service worker), hosted on the owner's AWS server. `IWafraStore` = browser **localStorage** via JS interop (JSON). |
| `tests/Wafra.Core.Tests` | xUnit | Port of the JS test suite: every rule, plus the checklist items. |

## Database
- Device: SQLite (free). Web: browser storage (free).
- Household sync (v4, later): Lambda + DynamoDB **always-free** tier, with a household code and per-record last-write-wins; alternative: the owner's on-prem DB behind the same sync API.

## Rules
- No secrets in the repo: no signing keys, keystores, provisioning profiles, AWS keys or tokens. Store signing happens on the owner's Mac/PC (keystore and certificates live outside the repo; CI uses GitHub Secrets set by the owner).
- Shared UI must not reference MAUI APIs directly; use interfaces (`IWafraStore`, `IPlatformServices`: Share file, Pick file, Haptic, OpenUrl) implemented per host.
- Same UX requirements as v2 (must-use, calculator keypad, 3 taps, RTL, Today briefing).

---

# v4 ADDITIONS (owner, 2026-12-08)

## A. Guided first-time setup (must exist on first run)
- **Setup wizard** (replaces the 3-step onboarding), each step skippable, with a progress bar and resume after the app closes: 1) language; 2) currency; 3) your wallets: Cash + bank(s) + e-wallet, with current balances (= opening balances); 4) income: salary amount + payday (creates the recurring item); 5) fixed monthly bills: rent, loan installment(s), internet/phone, subscriptions (quick toggles with amount + day → recurring items; an installment loan creates a Loan); 6) household: your name + partner name (optional); 7) first goal (optional, templates: Emergency fund, Laptop, Hajj/Umrah, Wedding, Car); 8) notifications permission (explains the value first; never asks on step 1); then Done → Home.
- **Guided tour** (coach marks) right after the wizard, 4–5 steps: keypad/+ button → Today briefing → Wallets tab → Goals tab → More/Help. Skippable; re-run from More → Help → "Show tour".
- **Setup checklist card** on Home until all items are done or dismissed: wallets, salary, bills, budget for top category, first goal, partner, notifications. Each item opens the right screen.
- State: `Settings.SetupProgress` (completed step keys), `Settings.TourDone`, `Settings.ChecklistDismissed`. Fully bilingual and RTL.

## B. Notifications (owner requested Firebase)
- **Layer 1: on-device scheduled reminders (default; private, offline, $0):** bill/installment due (the day before at the user's reminder time, and on the day), friends' debt due/overdue, budget ≥ 90% / over, goal behind (weekly), a daily "log today's spending?" nudge at a user-chosen time (default 21:00, skipped if a tx was already logged today), plus quiet hours. Core computes a deterministic `NotificationPlan(s, now)` → items {id, fireAt (local), titleKey, bodyKey, params, deepLink}. Hosts reschedule everything on every save/resume (cancel all + schedule the next 14 days, max 60).
- **Layer 2: Firebase Cloud Messaging (free):** remote push for announcements (topic `announcements-ar` / `announcements-en`) and future partner-sync alerts. **No financial data is sent to Firebase.** Token registration happens only after the user opts in. `google-services.json` / `GoogleService-Info.plist` are **not committed** (gitignored); CI injects them from GitHub Secrets; when they're absent, the build succeeds and FCM is disabled (feature flag).
- **Web:** Notification API + service worker `showNotification` for reminders while installed or open; FCM web push is optional later.
- **Settings → Notifications:** master toggle, per-type toggles, reminder time, daily nudge time, quiet hours, "Send test notification".
- Store notes: Android 13+ POST_NOTIFICATIONS runtime permission; exact alarms are NOT required (inexact is fine); iOS asks permission at wizard step 8.

## C. Bank SMS capture (owner, 2026-12-08)
Goal: turn bank SMS (e.g. sender "Arab Bank", "10.000 JOD debited ... CAREFOUR ... card 1234 ... balance ...") into transactions with minimal effort.
- **Allowlist:** only user-approved sender IDs are processed (the setup wizard suggests known Jordanian senders: Arab Bank, Housing Bank, Bank al Etihad, Cairo Amman Bank, Jordan Kuwait Bank, CliQ/JoPACC, Orange Money, Zain Cash; these are editable). Each sender maps to a wallet.
- **Parsing (Core, on-device, pure):** `SmsParser.Parse(sender, body, receivedAt)` → {amount, currency, direction debit|credit, merchant?, cardLast4?, balance?, occurredAt, fingerprint}. Arabic + English templates, Arabic digits, "JOD/د.أ/دينار". Unknown → null (never guess). OTP/marketing messages are ignored.
- **Privacy:** the raw SMS text is never persisted or uploaded; store only the parsed fields + fingerprint (SHA-256 of sender + body + timestamp) for de-duplication.
- **Pending inbox:** `PendingCapture` {id, fingerprint, sender, walletId, amount, direction, merchant, occurredAt, status pending|approved|dismissed, suggestedCatId?}. Duplicates (same fingerprint) are ignored.
- **Learning rules:** `CaptureRule` {id, sender?, merchantPattern (normalized contains/equals), catId, walletId?, memberId?, mode ask|auto}. After the user categorizes a capture, offer "Next time for <merchant>: Ask me / Add automatically". `auto` → the tx is created immediately (source = sms, captureId) + a notification with Undo. `ask` → a notification with category suggestions; one tap approves.
- **Notification:** "A 10.000 JOD transaction from Arab Bank. What was it?" → deep link `wafra://capture/<id>` → keypad prefilled (amount, wallet, note = merchant, date/time).
- **Platforms:** Android: BroadcastReceiver (RECEIVE_SMS) behind build flag `WAFRA_SMS`; Play requires a Permissions Declaration (SMS-based money management exception; verify the current policy). Fallbacks: a NotificationListener of the SMS app, or the share sheet "Share to Wafra". iOS: an Apple Shortcuts personal automation (Message from sender → Open URL `wafra://sms?sender=..&text=..`), with a guided step-by-step in AR/EN; the text is parsed then discarded. Web: "Paste SMS".
- **Settings → Bank SMS:** enable, sender allowlist ↔ wallet, rules list (edit/delete, mode), pending inbox, a "Test with sample SMS" button.

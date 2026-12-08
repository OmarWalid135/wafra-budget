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
tools/gen-pro-code.js   generates Pro unlock codes (node)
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
| `isPro(state)` / `validateProCode(code)` | code format `WAFRA-XXXX-YYYY`: YYYY = first 4 base36 chars (uppercase) of a simple deterministic hash (FNV-1a 32-bit) of `XXXX + 'wafra-salt-2026'` |
| `limits` | `{ freeGoals: 2, freeRecurring: 3 }`. `addGoal`/`addRecurring` throw `err_pro_required` when over the limit and not Pro |
| `exportJSON(state)` / `importJSON(state, json)` | backup `{app:'wafra', version:1, exported, state}`; import **merges by id** (restoring twice never duplicates) |
| `toCSV(state, fromIso?, toIso?)` | `date,type,category,amount,note` (Pro feature in UI) |
| `loadDemo(state, todayIso)` | realistic 2 months of demo data for a Jordanian user (salary 650 JOD, rent 250, groceries, transport, a "Laptop" goal 600 JOD, a "Emergency fund" goal, recurring salary/rent/internet) |

## Screens (bottom tab bar, 4 tabs + floating "+" button)
1. **Home | الرئيسية**: month header (‹ month ›), big "Safe to spend today", income/expense/net cards, top category budget bars (green <80%, amber 80–100%, red >100%), the last 5 transactions.
2. **Transactions | الحركات**: list grouped by day for the selected month, filter by category, tap to edit/delete.
3. **Goals | الأهداف**: goal cards with a progress ring/bar, "monthly needed", add/withdraw buttons, a new-goal form.
4. **More | المزيد**: Budgets (set a monthly budget per category), Recurring (list/add), Insights (category breakdown vs. last month), Settings (language, currency, backup export/import, CSV export [Pro], Pro unlock, load demo, reset all with typed confirmation, not `confirm()`).
- **"+" Quick Add sheet:** expense/income toggle; a big numeric keypad (or a numeric input with `inputmode="decimal"`); a category grid (one tap); optional note/date; Save. Above it, **Quick picks** chips (one tap = add immediately, with an Undo toast).
- **First run:** onboarding (language → currency → optional monthly salary amount, which creates the salary recurring → done).
- **Never use `alert`/`confirm`/`prompt`.** Use in-app toasts and sheets.

## Monetization (v1, offline)
- Free: everything except >2 goals, >3 recurring items, and CSV export.
- **Wafra Pro: 3 JOD one-time**, paid via CliQ / cash; the owner sends an unlock code generated by `tools/gen-pro-code.js`. (Client-side validation is acceptable for v1, and this is documented as a known limitation.)

## Docs (`docs/`)
- `README.md` (root): what it is, screenshots placeholder, run locally (`python -m http.server 8080` in `app/`), test command, structure.
- `docs/PRD.md`: problem, persona (Jordanian salaried 22–40), user stories with acceptance criteria, metrics (D7 retention, tx/day), and **the honest business case** (<5% for $100 in 90 days; payers needed: 34 × 3 JOD one-time per month).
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
5. **More:** Budgets, Recurring, Insights, Household (members, current member, Share with partner = export / Import partner file), Settings, Pro.
- Quick Add: + wallet selector (remembers last) + member (defaults to current) + type toggle Expense/Income/Transfer.

## Pro (v2)
Free: 2 wallets, 2 goals, 3 recurring, 3 debts. Pro (3 JOD one-time): unlimited + CSV + household members > 1 + assets. (`limits` object updated accordingly.)

## "Like the OS Calculator" (owner request): UX north star
Wafra must feel like the phone's built-in calculator: **instant, always ready, no friction.**
- **Quick Add = calculator keypad:** a full-width 4×5 grid of big keys (7 8 9 ÷ / 4 5 6 × / 1 2 3 − / . 0 ⌫ + / C = and Save), a large right-aligned display (LTR digits even in Arabic), and a live result. The user can type `3.5+2.25` or `12×3`. Core must expose `evalExpr(str)`: a safe parser for + − × ÷ and decimals, with operator precedence and **no `eval`/`Function`**; it returns a number or throws `err_expr`.
- Below the keypad: a one-row horizontal scroll of category chips (the last-used first), with wallet/member as small chips. **Save = 3 taps total** (digits → category → Save). Hardware-keyboard digits work on desktop.
- **Launch to add:** the manifest has a `shortcuts` entry "Add expense" (`./?add=1`), and when `?add=1` is present the app opens directly into the keypad. A setting "Open app on keypad" (default ON) makes every launch open the keypad first; closing it shows Home with the Today briefing.
- Haptic feedback via `navigator.vibrate(10)` where available; key press visual feedback; no animations > 150ms. Target: first paint < 1s, keypad interactive immediately.

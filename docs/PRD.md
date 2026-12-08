# Wafra | وفرة: Household Money Manager, Product Requirements (v2)

**Status:** in build · **Date:** 2026-12-08 · **Source of truth for behavior and APIs:** [SPEC.md](../SPEC.md), including the v2 addendum.

## 1. Problem

Salaried households in Jordan often reach the 20th of the month and don't know where the salary went. Several other things also go untracked: the rent and car installment due next week, the 50 JOD a friend still owes, and what the family is actually worth once you count the gold and the apartment. Existing budget apps are English-first, priced in USD, need accounts and bank sync, treat money as one person's, and ask for too much daily effort. People stop logging within a week, and then the app is useless.

## 2. Positioning

**Wafra is the household money manager that is as quick to use as the phone's calculator.** Open it, and it tells you what matters today. Adding an expense takes 3 taps. Husband and wife see the same picture. It works offline, for free, in Arabic.

## 3. Persona

**Omar (32) and Sara (29), a married couple in Amman.** They are both salaried, use Android and iPhone, and are Arabic-first.
- Their money sits in cash, at Arab Bank and in a CliQ wallet. They have a car loan (180 JOD × 48), pay rent of 250 JOD, and buy fast food and coffee daily.
- They want one number for today ("how much can we spend?") and one number for life (net worth, including 30 g of 21k gold and the apartment).
- They lend to and borrow from friends and family, and forget who owes what.
- They are saving for a laptop, an emergency fund and a Hajj/Umrah fund.
- They won't create accounts or pay subscriptions. They would pay a small one-time amount if the app earns it.

Secondary persona: single salaried users aged 22–40, including English-preferring users and users in EGP/SAR/AED/USD.

## 4. Product principle: must-use

The user should feel **they lose something if they don't open Wafra today**. Every release is judged on this. The pillars:

| # | Pillar | What the user gets |
|---|---|---|
| P1 | **Today briefing** | Shown when the app opens: safe-to-spend, bills and installments due within 7 days, friends' debts due or overdue, budget alerts, goals behind schedule, and items auto-posted today. Up to 5 items, most urgent first. This replaces push notifications at $0 and with no server. |
| P2 | **Net worth** | One true picture: wallets + assets (gold, property, vehicles) + goal savings + money owed to me − money I owe − remaining loan balances. |
| P3 | **Zero-effort entries** | 3-tap add, quick picks, and recurring auto-posting for salary, rent, installments, subscriptions and automatic goal savings. |
| P4 | **Household** | Husband and wife share one picture, and every transaction records who paid. |
| P5 | **Never forget a loan** | Friends' loans with a one-tap WhatsApp reminder (`wa.me`, free). |
| P6 | **Calculator-speed add** | The quick-add sheet is a calculator keypad (`2.5+1.25`), opens from a home-screen shortcut, and can be the launch screen. |

**Non-goals for v2:** bank sync, server accounts, real-time multi-device sync (planned for v3), investment or stock tracking, push notifications.

## 5. User stories and acceptance criteria

### Core (from v1)

| # | Story | Acceptance criteria |
|---|---|---|
| US1 | Set up in under a minute | Onboarding asks for language, then currency, then an optional salary, then finishes. Arabic and JOD are preselected. A salary creates a monthly recurring income. |
| US2 | Add an expense in 3 taps or fewer | Keypad digits → category chip → Save. Expressions such as `2.5+1.25` and `12×3` evaluate live with operator precedence. An invalid expression shows `err_expr` and saves nothing. |
| US3 | Repeat a common expense in 1 tap | Quick-pick chips show the top combos from the last 60 days. One tap adds the transaction and shows an Undo toast. |
| US4 | Know what I can safely spend today | Safe-to-spend = remaining budget ÷ days left (including today). It is never negative and falls back to income − expense if no budgets are set. |
| US5 | Salary and bills post themselves | Each missed occurrence posts exactly once (deterministic ids), including catch-up after days away. |
| US6 | See budget health | Bars are green below 80%, amber from 80% to 100%, and red above 100%. |
| US7 | Back up and restore | JSON export and import. Importing the same file twice creates no duplicates. |
| US8 | Works offline | After the first visit, airplane mode opens the app and every feature works. |
| US9 | Arabic or English | Language switches instantly. Arabic is RTL, and amounts and the keypad use Latin digits. |

### New in v2

| # | Story | Acceptance criteria |
|---|---|---|
| US10 | **Wallets and transfers:** track cash, bank and e-wallet separately | Each wallet balance = opening balance ± its transactions, transfers, goal movements and debt movements. A transfer moves money between wallets and is excluded from income, expense and budgets. Quick Add remembers the last wallet used. |
| US11 | **Shared household:** my spouse and I see one picture | Each transaction records `memberId` (defaults to the current member). The month summary shows spending by member. "Share with partner" exports a household file, and importing the partner's file merges by id, so importing twice is a no-op. |
| US12 | **Friends' loans:** never forget who owes whom | Debts are recorded as lent or borrowed, with an optional due date. Partial payments are allowed. A debt closes automatically at 0, and overpaying returns `err_overpay`. Overdue debts appear in the Today briefing. "Remind" opens WhatsApp with a polite AR/EN message that includes the amount and due date. |
| US13 | **Gold and property:** count what we own | Gold value = grams × the user-entered price per gram for its karat (24/21/18). Property, vehicles and other assets use a user-estimated value. All of these count toward net worth. |
| US14 | **Daily vs. monthly spending:** see small daily leaks separately from fixed bills | Each category is daily or monthly. Home shows the split for the month. |
| US15 | **Installment loans:** know how many installments remain | Adding a loan (monthly payment × total months) creates a recurring installment that counts down and stops at 0. The remaining balance = payment × unposted installments, and it counts as a liability in net worth. Upcoming installments appear in the Today briefing. |
| US16 | **Goal tracking:** know whether we are on track | Each goal shows done, on track, behind or no deadline. It is behind when saved < target × elapsed/total − 5%. The goal also shows the expected amount by now and the monthly amount needed, and optionally an automatic monthly contribution from a wallet. Milestone toasts appear at 25/50/75/100%. |
| US17 | **Today briefing:** opening the app tells me what matters | Up to 5 items, sorted by severity and then date: bills due within 7 days, overdue debts, budgets above 80%, goals behind, and items auto-posted today. |
| US18 | **Net worth:** one number for our whole picture | Shows wallets, assets, goals, receivables, payables, loans and the total, with a breakdown. |
| US19 | **Launch to add** | The "Add expense / أضف مصروف" home-screen shortcut (`./?add=1`) opens directly on the keypad, offline too. The setting "Open app on keypad" is on by default, and closing the keypad shows Home. |

## 6. Free vs. Pro

| | Free | **Pro: 3 JOD one-time** |
|---|---|---|
| Wallets | 2 | Unlimited |
| Goals | 2 | Unlimited |
| Recurring items | 3 | Unlimited |
| Friends' debts | 3 | Unlimited |
| Household members | 1 (only you) | Multiple (spouse/family) |
| Assets (gold, property, vehicles) | Not included | Included |
| CSV export | Not included | Included |

Payment is by CliQ or cash. The owner sends a `WAFRA-XXXX-YYYY` code generated by `tools/gen-pro-code.js`. **Known limitation:** validation happens in the browser, so a technical user can forge codes. This is accepted for v2; see [ARCHITECTURE.md](ARCHITECTURE.md#pro-codes-known-limitation).

## 7. Metrics

There is no backend, so v2 ships **no telemetry**. The table states how each metric is measured and its limits.

| Metric | Target | How we measure it |
|---|---|---|
| D1 / D7 / D30 retention | D1 ≥ 40%, **D7 ≥ 20%** (go/no-go floor), D30 ≥ 10% | **Proxy:** daily unique devices requesting `sw.js`, from CloudFront standard logs. Browsers check `sw.js` for updates when the app opens. **Beta cohort:** 20 named testers, including 5 couples, report weekly. |
| Transactions per active user per day | ≥ 1.5 | Beta cohort shares the in-app month summary or a backup export (voluntary). |
| Briefing opens | ≥ 1 per day per active user | Beta cohort interviews. |
| Pro sales | ≥ 34 per month at steady state | The owner's CliQ/cash records plus the log of issued codes. |

## 8. The honest business case

**Decision record.** The owner chose to build a personal/household budget app **against the board's advice** (CEO + BA). We are building it as well as we can and recording the odds here so the outcome is judged fairly.

- **Probability of reaching $100/month within 90 days: below 5%.** The category is crowded, people expect it to be free, and one-time pricing means revenue only comes from new buyers each month.
- **Revenue math.** Pro is 3 JOD one-time, and 1 JOD ≈ $1.41.
  - Strict break-even for $100/month: 100 ÷ 4.23 ≈ **24 sales/month**.
  - **Planning target: about 34 sales/month** (102 JOD ≈ $144). This leaves headroom for payment friction, free tester codes and refunds, and still clears $100.
  - At about 2% free-to-Pro conversion, this needs **about 1,700–2,000 active users** (34 ÷ 0.02 = 1,700, plus a buffer for churn), with a constant inflow of new ones, because nobody pays twice. Household Pro (spouse plus assets) is the most likely trigger to pay.
- **Cost:** $0 hosting on the AWS free tier, guarded by a $1 budget alarm ([DEPLOY-AWS.md](DEPLOY-AWS.md)). The only real cost is team time.

### Key risk: daily-entry churn

Budget apps die when users stop logging, and most drop-off happens within days. Mitigations:

1. **Calculator-speed 3-tap add**, with a launch shortcut straight to the keypad.
2. **Quick picks:** common entries take 1 tap and can be undone.
3. **Recurring auto-posting:** salary, rent, installments, subscriptions and goal savings post themselves, with catch-up. The month looks right even on lazy weeks.
4. **A reason to open it every day:** the Today briefing (due bills, overdue friends, goals behind) gives value even on days with nothing to log.

Other risks:
- No push reminders, because a PWA can't send them without a server. The Today briefing partially compensates.
- Storage can be cleared, so data can be lost. Mitigated by backup export and the partner file.
- Household sync is manual (file exchange) until v3.
- Pro codes can be shared or forged. This is accepted.

### 90-day go/no-go

Days are counted from public launch.

| Checkpoint | Condition | Action |
|---|---|---|
| Day 30 | D7 proxy < 10% | Fix onboarding and quick-add before any marketing. |
| **Day 60** | **D7 retention < 20%, or fewer than 10 Pro sales in total** | **Stop.** Freeze it as a free offline tool (hosting stays at $0) and move effort elsewhere. |
| Day 90 | ≥ 34 sales in the last 30 days | Continue and start v3 household sync. |
| Day 90 | Between the two | One more 30-day iteration on a single hypothesis, then decide. |

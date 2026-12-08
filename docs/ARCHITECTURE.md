# Architecture: Wafra | وفرة (v2)

The app is static files with no build step, no runtime dependencies and no server. Everything runs in the browser, and state lives in `localStorage`. The contract is defined in [SPEC.md](../SPEC.md); this document explains how the pieces fit together.

## 1. Modules

```
 index.html ── loads ─▶ i18n.js ─▶ core.js ─▶ app.js        registers ─▶ sw.js
 (UI shell,             window.I18N  window.Core  UI controller        (offline cache)
  5 tabs + "+")         {en, ar}     pure logic   DOM + storage
```

| Module | Responsibility | Must NOT |
|---|---|---|
| `app/core.js` | All domain logic: validation, money rounding, summaries, safe-to-spend, recurring catch-up, wallets, debts, loans, assets, net worth, Today briefing, `evalExpr`, import/merge, Pro limits, v1 → v2 `migrate`. UMD: `window.Core` in the browser, `module.exports` in Node. | Touch the DOM, `localStorage`, `Date.now()` without an injectable date, or use `eval`/`Function`. |
| `app/app.js` | Renders screens, handles events, calls Core, persists state, registers the SW, reads `?add=1`. | Contain business rules. Anything testable belongs in Core. |
| `app/i18n.js` | `window.I18N = {en, ar}`, key → string. Core's `DomainError(code)` codes are i18n keys. | Contain logic. |
| `app/styles.css` | Mobile-first, RTL through logical properties, 44 px touch targets, the keypad grid. | Use animations longer than 150 ms. |
| `app/sw.js` | Versioned cache-first app shell. | Cache cross-origin requests or non-GET requests. |
| `tests/core.test.js` | Zero-dependency Node tests of Core. | |
| `tools/gen-pro-code.js` | Owner-only Pro code generator. | Ship inside `app/`. |

## 2. Data flow

```
 user tap ─▶ app.js handler ─▶ Core.fn(state, input)  ── throws DomainError(code) ─▶ toast(I18N[lang][code])
                                     │ mutates/returns
                                     ▼
                              state (in memory) ─▶ save(): localStorage['wafra.v1'] = JSON
                                     │
                                     ▼
                                render(screen)
```

**On app start:**
1. `load()`: parse `localStorage['wafra.v1']`, or use `Core.defaultState(lang)` if nothing is stored.
2. `Core.migrate(state)`: v1 → v2. This step is idempotent.
3. `Core.postDueRecurring(state, today)`: catch-up posting with deterministic ids `rec_<id>_<date>`, which respects `remainingCount` and goal recurrences.
4. `save()`.
5. Render Home with `Core.todayBriefing`, or open the keypad if `?add=1` is present or "Open app on keypad" is on.

**Invariants:**
- One storage key (`wafra.v1`), with `state.version` inside it. The key name is kept for v2 so existing data is found.
- Every write goes through Core and is followed by `save()`.
- All ids come from `Core.uid()`, except deterministic recurring ids.
- Merges (import, partner file) go by id, so applying the same file twice is a no-op.
- Dates are local `YYYY-MM-DD` strings. Never use `toISOString()` for dates.
- Money is rounded per currency: 3 dp for JOD and 2 dp for others.

## 3. Offline strategy

| Concern | Approach |
|---|---|
| App shell | `sw.js` precaches `./`, `index.html`, `styles.css`, `i18n.js`, `core.js`, `app.js`, `manifest.webmanifest` and `icon.svg` in the cache `wafra-vN`. |
| Fetch | Cache-first for same-origin GET, with a network fallback, and successful responses are cached at runtime. **Navigations ignore the query string**, so `./?add=1` (the manifest shortcut) is served from the cached shell offline. An offline navigation miss falls back to `index.html`. |
| Updates | Bump `CACHE_VERSION`, then deploy. The new SW installs, precaches with `cache: 'reload'`, calls `skipWaiting()`, and on activate deletes old `wafra-*` caches and calls `clients.claim()`. The open page keeps running the old JS until the next launch. `app.js` may listen for `controllerchange` and offer a reload. |
| HTTP caching | `sw.js`, `index.html` and the manifest are served with `no-cache`; other assets with a 7-day cache. See [DEPLOY-AWS.md](DEPLOY-AWS.md). |
| Data | Data only ever lives in `localStorage` (about 5 MB, which is years of transactions). Loss risks are "clear site data" and iOS evicting storage for PWAs that aren't installed. Mitigations: backup export, the partner file, and onboarding text that asks users to install. |
| Reminders | No push without a server. The **Today briefing** computes what is due each time the app opens. |

## 4. Pro codes: known limitation

Codes have the format `WAFRA-XXXX-YYYY`, where `YYYY` is derived from an FNV-1a hash of `XXXX` plus a salt that ships in `core.js`. Anyone who reads the source can generate valid codes, and a code can be shared. **This is accepted for v2:** the price is 3 JOD, there is no server, and the cost of building enforcement is higher than the revenue at risk. If piracy becomes measurable, v3 can move validation server-side (§6) with signed, device-bound codes.

## 5. Household sync v2 (now, $0)

Members are stored in `settings.members`, and every transaction has a `memberId`. "Share with partner" exports the full state (`exportJSON`). The partner imports it with `Core.mergeHousehold`, which merges by id across tx, wallets, goals, debts, assets, loans and members. Sync is manual, typically by sending the file over WhatsApp. A deletion doesn't propagate, because there are no tombstones in v2; this is documented for the v3 design below.

## 6. Future work: v3 household sync (design only, still $0)

**Goal:** both partners' phones converge automatically without accounts, while staying inside AWS always-free limits.

```
 phone A ──┐                                           ┌── phone B
 (offline  │  POST /sync {householdCode, since, ops[]} │  (offline
  queue)   └──▶ Lambda Function URL (HTTPS, no API GW) ◀┘   queue)
                         │
                         ▼
                DynamoDB table  wafra_sync
                PK = householdCode   SK = <recordType>#<recordId>
                attrs: rev (int), updatedAt, updatedBy (memberId), deleted (bool), data (JSON)
```

- **Household code:** a random 128-bit secret, shown as a QR code or short phrase, generated on the first device and shared once by the partner scanning it. The code is the only credential, so treat it like a password; rotating it creates a new household. The Lambda stores only `sha256(code)` as the partition key.
- **Protocol:** the client keeps an outbox of changed records, and each change bumps `rev` and `updatedAt`. `POST /sync` sends ops and receives every record with `updatedAt > since`. The protocol is pull + push in one call and idempotent per `(recordId, rev)`.
- **Conflict rule: last write wins per record id.** A higher `rev` wins, then a later `updatedAt`, then `updatedBy` as a deterministic tie-break. Most records are effectively immutable: a tx is rarely edited, and recurring posts have deterministic ids. That makes conflicts rare and LWW acceptable. Deletes are tombstones (`deleted: true`) kept for 90 days.
- **Offline-first is unchanged:** `localStorage` stays the source of truth on each device, and sync is opportunistic, running on open and on `online` events.
- **Cost:** Lambda always-free covers 1 M requests and 400 K GB-s per month. DynamoDB always-free covers 25 GB storage and 25 RCU/WCU (provisioned). Function URLs carry no API Gateway charge. CloudFront stays as-is. The $1 budget alarm also covers these services.
- **Security:** HTTPS only, CORS locked to the CloudFront domain, a payload size cap, per-household rate limiting (a DynamoDB counter with TTL), and no personal data beyond what users type. End-to-end encryption with a key derived from the household code is optional, and the server would then store only ciphertext.
- **Alternative (owner's on-prem DB):** the same protocol can target an on-prem endpoint later. The client depends only on `POST /sync` semantics, not on DynamoDB.

## 7. Platform notes

- **iOS:** `apple-touch-icon.png` (180 × 180) is in `app/`, but `index.html` must link it, together with the `apple-mobile-web-app-*` meta tags and `viewport-fit=cover`. Manifest `shortcuts` are not supported on iOS.
- **Android native:** a Capacitor 9 shell (`capacitor.config.json`, `webDir: app`). `android/` is generated in CI and not committed. The web app uses plain web APIs only. See [MOBILE.md](MOBILE.md).
- **`purpose: "any maskable"`** on a single icon is accepted by browsers, but Lighthouse may warn. The mark stays inside the 80% safe zone. Separate `any` and `maskable` PNGs are a later polish item.

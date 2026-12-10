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
| `app/core.js` | All domain logic: validation, money rounding, summaries, safe-to-spend, recurring catch-up, wallets, debts, loans, assets, net worth, Today briefing, `evalExpr`, import/merge, v1 → v2 `migrate`. UMD: `window.Core` in the browser, `module.exports` in Node. | Touch the DOM, `localStorage`, `Date.now()` without an injectable date, or use `eval`/`Function`. |
| `app/app.js` | Renders screens, handles events, calls Core, persists state, registers the SW, reads `?add=1`. | Contain business rules. Anything testable belongs in Core. |
| `app/i18n.js` | `window.I18N = {en, ar}`, key → string. Core's `DomainError(code)` codes are i18n keys. | Contain logic. |
| `app/styles.css` | Mobile-first, RTL through logical properties, 44 px touch targets, the keypad grid. | Use animations longer than 150 ms. |
| `app/sw.js` | Versioned cache-first app shell. | Cache cross-origin requests or non-GET requests. |
| `tests/core.test.js` | Zero-dependency Node tests of Core. | |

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

## 4. Business model: free, ad-supported (owner, 2026-12-09)

Wafra has no Pro tier, no limits and no in-app purchases; revenue comes from one Google banner at the bottom (AdMob in the apps, AdSense on the web). No financial data reaches the ad SDK, consent goes through Google UMP, and ads stay non-personalized until consent (SPEC.md, "Ads and privacy"). The former Pro unlock codes (FNV codes in the prototype, ECDSA-signed codes in v3) and the owner-only issuer `tools/WafraProIssuer` were removed; git history keeps them. Old documents that still carry `proCode` or other Pro fields load normally and the fields are dropped.

## 5. Household sync v2 (now, $0)

Members are stored in `settings.members`, and every transaction has a `memberId`. "Share with partner" exports the full state (`exportJSON`). The partner imports it with `Core.mergeHousehold`, which merges by id across tx, wallets, goals, debts, assets, loans and members. Sync is manual, typically by sending the file over WhatsApp. A deletion doesn't propagate, because there are no tombstones in v2; this is documented for the v3 design below.

## 6. Future work: v3 household sync (design only, still $0)

> **Superseded (2026-12-10):** live sync shipped on Firebase Cloud Firestore with end-to-end encryption and share-link invites instead of this AWS design. See [SYNC.md](SYNC.md).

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

## 8. v3 (.NET) hosts: storage safety

### Storage (both hosts persist the same state JSON through Core's `WafraJson`)

| | Wafra.App (MAUI) | Wafra.Web (Blazor WASM) |
|---|---|---|
| Where | SQLite `FileSystem.AppDataDirectory/wafra.db3`, table `wafra_state`, one row (`id=1`, `version`, `json`, `updated_at_utc`), written with `InsertOrReplace` in a transaction (WAL) | localStorage key `wafra.net.v1`, value `{"wafraStore":1,"rev":N,"savedAt":…,"state":{…}}` |
| Library | sqlite-net-pcl 1.11 / SQLitePCLRaw 3 (bundled SQLite 3.53 on Android/Mac/Windows, system SQLite on iOS) | `wwwroot/js/wafra-web.js` |
| First run | only when the row is absent | only when the key is absent |
| Unreadable / empty / invalid / newer `version` (W03) | `LoadAsync` throws `InvalidDataException` → AppState shows Recovery; every save throws `StoreReadOnlyException` until the user explicitly resets (`IWafraStoreEvents.ResetAsync`), which first keeps a copy (`wafra.db3.corrupt-<ts>` / `wafra.net.v1.corrupt.<ts>`) | same |
| Concurrent writers (W02) | one process: not applicable | compare-and-swap on `rev` inside a cross-tab lock (Web Locks API; localStorage lease fallback). A stale tab gets `StoreConflictException` ("Updated in another tab: reload"); its state is kept in memory and stashed in `wafra.net.v1.unsaved`. The `storage` event raises `ExternalChange` so other tabs reload. |

Normalized per-entity tables (needed for per-record last-write-wins sync) are a v4 item; the `version` column/field
lets that migration recognise this layout.

## 9. Merge format versioning (`hashSchema`, W56)

Household merge is last-writer-wins on `(updatedAt, deviceId)`. When both are equal but the content differs, the higher `WafraService.ContentHash` wins (W45). That hash is computed over `WafraService.ContentCanonicalJson`. Two builds with different canonical forms can therefore pick different winners for the same pair of records (review 10: 380 on one phone, 390 on the other), and the households would silently disagree on money.

- **Constant.** `WafraService.HashSchemaVersion` (currently **2**) names the canonical form.
- **Every export carries it.** Backups and household files both write `"hashSchema": 2` at the envelope root, next to `app`, `version` and `exported`.
- **Envelope version 3 (review 11).** New exports use `"version": 3` (`WafraService.EnvelopeVersion`). This is the version of the envelope, not of the ledger: `state.version` stays `StateVersion` = 2.
  - Why: older readers ignore `hashSchema`. The .NET reader at f7a8885/477a8cf/803b55a and the JS prototype before review 11 accept only envelope versions 1–2 (`v < 1 || v > StateVersion` → `err_backup`). They therefore refuse new files outright, instead of merging them with their own, different tie-break.
  - Verified against the real old code: the f7a8885 Core, built from `git archive`, and the f7a8885 `app/core.js` both reject a new export for restore and for household merge. The same file relabelled as envelope 2 would have been accepted.
  - `Review11Tests` keeps a verbatim, test-only copy of the f7a8885 envelope check and asserts it rejects every new export.
- **New readers.** The .NET reader restores envelopes 1–3.
- **JS prototype: native files are refused (review 13, decision: the prototype is not a shipped product).** `app/core.js` does not emulate native sync semantics (tombstones, LWW versions, content tie-break). It refuses, before touching state, every file written by the Wafra app, for both `importJSON` and `mergeHousehold`, with `err_native_backup` ("This backup is from the Wafra app. Open it in the Wafra app (phone or web), not this prototype. Nothing was changed.").
  - A file is native if it has envelope version ≥ 3, a `hashSchema`, a `settings.deviceId`, or any record (in any collection or `settings.members`) carrying `updatedAt`, `deviceId` or `deleted`.
  - Prototype-to-prototype files (envelope 1–2, none of those fields) restore and merge exactly as before.
  - The prototype's currency rule now matches native `CanChangeCurrency`: another currency is adopted only by a financially empty ledger, otherwise `err_currency`.
  - The review-11/12 JS paths (envelope-3 restore, `err_merge_version`, tombstone application) were removed, so there is no half-supported mode.
- **Household merge requires the same schema.** `MergeHousehold` refuses a payload whose `hashSchema` is missing or different, with `err_merge_version` ("Your partner's Wafra is a different version. Update the app on both phones, then share again."). Nothing is merged or re-stamped.
- **Restore accepts any schema.** `ImportJson` doesn't use the content tie-break: an equal stamp takes the backup's copy. This includes JS-prototype backups, which have no `hashSchema`.
- **RULE.** Any change to `ContentCanonicalJson`, or to what it hashes, **must bump `HashSchemaVersion`**. That includes:
  - canonicalization rules;
  - which properties are hashed;
  - number and string formatting;
  - the round-trip normalization;
  - a v1 property's type or initializer.

  Enforcement:
  - `Review8Tests.ContentHash_IsPinnedToALiteralValue` pins the canonical text and SHA-256 of a sample record and asserts they belong to `HashSchemaVersion == 2`. Changing the canonical form fails that test until both literals are re-pinned and the schema is bumped together.
  - `Review9Tests.HashSchemaV1_PropertyListIsPinned` enforces the forward-compatibility rule: a new property must be absent from a fresh record's JSON.
- **If older readers must refuse again.** When a future change must stop already-built readers from merging, bump `EnvelopeVersion` as well. Their only gate is `version > their max`.
- **History.**
  - Schema 1: review-7/8 builds; never shipped.
  - Schema 2: W54. Only null is omitted, and records are round-trip normalized.
- **Rollout.** Both phones must run builds with the same `HashSchemaVersion` to share. A schema bump therefore needs both partners to update, which the error message says.

# Live household sync (end-to-end encrypted, Firebase)

Optional, in the Android and iPhone apps only (the web app has no AES-GCM in WebAssembly and keeps `connect-src 'self'`).
Off until a user taps **More → Household → Start sync and invite partner**. The partner-file exchange still works as before.

## How it works
- **Invite = key.** Starting sync makes a random 32-byte household secret. The invite link is
  `https://<web app>/join.html#k=<secret, base64url>`; the fragment never reaches a server. `join.html` opens
  `wafra://join?k=…` (iOS `OpenUrl`, Android `MainActivity` VIEW filter) or offers the store links and "copy link" (paste it in
  the Household screen). Joining always asks for confirmation first (a link alone never joins).
- **Derived values** (`HouseholdKey`): household id = SHA-256("wafra-hh-v1|id|" + secret), the Firestore path; AES key =
  HMAC-SHA256(secret, "wafra-hh-v1|enc"); device tag = HMAC(secret, "…|dev|" + deviceId)[..22]. The server never sees the secret.
- **Snapshot per phone** (`HouseholdSyncService`): each phone uploads its whole ledger (`ExportJson`, tombstones included),
  gzip + AES-256-GCM (`SyncCrypto`, associated data = household|device|generation), and merges every partner snapshot with
  `WafraService.MergeHousehold` (per-record last write wins, tombstones, idempotent). It uploads only when the ledger
  fingerprint (`AppState.LedgerFingerprint`: records + members + gold prices + currency, sorted) changed, so two phones converge
  and then stop writing. Rounds: app start, resume, 3 s after a save, every 45 s while open, "Sync now".
- **Storage** (`Wafra.App/Services/FirestoreHouseholdCloud.cs`, Firestore REST, no SDK):
  `households/{hid}/devices/{tag}` = `{g: generation, n: chunks}`, `households/{hid}/chunks/{tag}_{g}_{i}` = `{d: bytes ≤ 700 KB}`.
  A push is one atomic `:commit` (new chunks + head + delete of the previous generation's chunks).
- **Auth:** each phone signs in anonymously (Identity Toolkit REST); the refresh token and the household key live in the OS secure
  store (`MauiSyncLocalStore`), never in the ledger, backups or partner files. Leaving deletes this phone's documents.
- **Rules:** `firebase/firestore.rules` (signed-in only, household paths only, key and size checks, no collection-group reads).
- **Privacy guard:** Wafra.Core and Wafra.UI still reference no network API (PrivacyClaimTests); the HTTP client lives in Wafra.App.

## Firebase setup (once, owner)
1. Firebase console → new project (Spark, free). Analytics off.
2. Build → Authentication → Sign-in method → enable **Anonymous**.
3. Build → Firestore Database → create (production mode, region near users).
4. Firestore → Rules → paste `firebase/firestore.rules` → Publish.
5. Project settings → General → add a **Web app** → copy `projectId` and `apiKey` into `src/Wafra.App/Services/SyncConfig.cs`
   (the Web API key is a public identifier, not a secret). Optional: in Google Cloud → Credentials, restrict the key to
   Identity Toolkit API, Token Service API and Cloud Firestore API.
6. Redeploy the web app (so `join.html` is live) and ship a new app build.

Free tier: about 2 reads per phone per 45 s while the app is open, plus one write per change; far inside 50 K reads / 20 K writes a day for
a few hundred households. If it grows, raise the poll interval in `HouseholdSyncOptions`.

## Limits
- Last write wins per record: two phones editing the same entry before syncing keep the later edit.
- Both phones need the same currency and a compatible app version (err_currency / err_merge_version are shown in the Household screen).
- Anyone with the invite link can read and change the household's data. There is no key rotation yet: to revoke, everyone stops
  syncing and one phone starts a new household.

# External Code Review Log

**Reviewer:** ChatGPT (external) · **Scope:** `app/`, `tests/`, `tools/`, `scripts/`, `.github/` · **Spec:** [SPEC.md](../SPEC.md), v2

## How to use this log

1. Paste each finding as one row. Keep the reviewer's wording in **Finding** and add our reasoning in **Notes**.
2. **Severity:**
   - `critical`: data loss, money miscalculation, or a security issue.
   - `high`: spec violation or broken feature.
   - `medium`: edge-case bug or UX/accessibility issue.
   - `low`: style or nit.
3. **Status:**
   - `open`
   - `fixed` (add the commit or PR)
   - `wontfix` (give the reason)
   - `duplicate` (give the id)
   - `invalid` (give the reason)
4. Use `file:line` from the reviewed revision, and write the revision below.

**Reviewed revision:** `<commit sha>` آ· **Date:** `YYYY-MM-DD`

| ID | Severity | File:line | Finding | Status | Notes / fix ref |
|---|---|---|---|---|---|
| CR-001 | | | | open | |
| CR-002 | | | | open | |
| CR-003 | | | | open | |

## Summary

| Severity | Open | Fixed | Won't fix |
|---|---|---|---|
| critical | 0 | 0 | 0 |
| high | 0 | 0 | 0 |
| medium | 0 | 0 | 0 |
| low | 0 | 0 | 0 |

**Release gate:** no open `critical` or `high` findings, and `node tests/core.test.js` passes.

## Review 1: ChatGPT, commit 39eff5e (2026-12-08). Verdict: NO-GO for TestFlight/Play internal

| ID | Severity | Location | Finding | Owner | Status |
|---|---|---|---|---|---|
| W01 | Blocker | .gitignore | Platforms/Android + iOS (incl. PrivacyInfo.xcprivacy) were git-ignored by the Capacitor rules `android/` `ios/` | CEO | Fixed in this commit series (anchored to `/android/` `/ios/`) |
| W02 | High | Wafra.Web LocalStorageWafraStore | Two tabs: last full-ledger save erases the other's entry | Host | Fixed (review-1 fixes) |
| W03 | High | wafra-web.js / LocalStorageWafraStore | Read error / empty value treated as first run â†’ onboarding can overwrite ledger | Host | Fixed (review-1 fixes) |
| W04 | High | AppState.ActAsync / QuickAdd | Returns success when persistence failed; import Retry saves old state | UI | Fixed (review-1 fixes) |
| W05 | High | SettingsPanel / WafraService.Data | Currency switch relabels history and changes precision; merge currency guard only counts tx | Core+UI | Fixed (review-1 fixes) |
| W06 | High | WafraService.Data / WafraService | Import doesn't range-check opening balances â†’ long overflow after commit | Core | Fixed (review-1 fixes) |
| W07 | High | WafraService.Plans | Catch-up swallows posting errors yet advances schedule; import omits recurring wallet check | Core | Fixed (review-1 fixes) |
| W08 | High | WafraService.Migrate | Older app stamps newer ledger as v2 and overwrites unknown fields | Core | Fixed (review-1 fixes) |
| W09 | High | ProPanel / import | Native app steers to CliQ/code and backup can grant Pro; store IAP rules | UI+Host | Fixed (review-1 fixes) |
| W10 | High | RELEASE-IOS.md | PrivacyInfo.xcprivacy missing from archive | CEO | Fixed by W01 (now tracked); verify in built IPA |
| W11 | High | DEPLOY-AWS.md | Legacy `app/` sync with `--delete` could wipe the Blazor site | Host | Fixed (review-1 fixes) |
| W12 | High | WafraService.Money | Client ships MakeProCode, so web codes are forgeable | Core | Fixed (review-1 fixes) |
| W13 | Medium | WafraService.Data | Duplicate ids inside one import collection not rejected | Core | Fixed (review-1 fixes) |
| W14 | Medium | service-worker.published.js | Cache prefix shared per origin across subpaths | Host | Fixed (review-1 fixes) |
| W15 | Medium | tests/core.test.js | Needs tools/gen-pro-code.js | CEO | Not a repo bug: tools/ was left out of the review ZIP (it's in the repo). The next ZIP will include it |

## Review 2: ChatGPT, commit e71afb1 (2026-12-09). Verdict: hold the SMS-enabled build

Scope: SPEC v4 (setup wizard, notifications/FCM, bank SMS capture, MCP server, multi-income, cashflow safe-to-spend). Each owner engineer verifies a finding against the code before fixing it, and marks it "Not reproduced" with its reasoning if it does not hold.

| ID | Sev | Area / owner | Finding (summary of the reviewer's wording) | Fix direction | Status |
|---|---|---|---|---|---|
| W16 | high | Core+UI | `wafra://sms` link supplies its own sender/text; `userShared` bypasses the allowlist and an auto rule can post a transaction; the fingerprint uses the current time, so repeated links aren't deduped | Explicit capture origin; auto-post only from the Android receiver; shared/pasted/URL input → preview requiring approval; idempotent approval id | UI: Fixed (review-2). `wafra://sms` → origin Link, Paste SMS → Pasted, share target → Shared (`IngestSharedSmsAsync(sender, text, origin)`); all open as a QuickAdd approve-mode preview, nothing is booked until Save, no Undo toast; a Receiver origin passed there is downgraded to Shared. `IngestSmsAsync(..., CaptureOrigin)` plus a bool overload (true → Shared, false → Receiver) for the host. Tests: SmsReview2Tests.UserProvidedSmsIsAlwaysAPreview (Pasted/Shared/Link with an auto rule), SmsTests.PasteApproveRememberThenAutoAdds (link → preview; Receiver → auto). Core part: see Core Core: Fixed (review-2). CaptureOrigin + IngestSms(…, origin); only Receiver auto-posts (allowlist required); Shared/Pasted/Link → pending capture with SuggestedCatId, fingerprint SmsParser.ContentFingerprint (sender|text, no time) so repeats are duplicates; PendingCapture.Origin stored. Tests: Review2Tests.W16_*. |
| W17 | high | Core | Two devices approving the same capture offline → two txs survive merge (no deterministic tx id) | One canonical tx id per capture (auto, approve, undo, re-approve); test both merge orders | Fixed (review-2): capture id = cap_<20 hex of fingerprint>; its only tx id = CaptureTxId = "tx_" + captureId = tx_cap_<hash> for auto-post, approval and re-approval (resurrects the same id); merge test in both orders, idempotent on re-merge |
| W18 | high | Host | Android headless SMS save vs. UI load race; SQLite single-row replace doesn't compare revisions → lost capture or lost UI edit | Persisted revision + compare-and-swap in the SQLite transaction; reload + replay on conflict | Fixed (review-2). Reproduced by reasoning: the old store replaced row 1 blindly. `SqliteWafraStore` now persists a `rev` column (CreateTable adds it to existing databases; legacy rows read as 0). Each store instance remembers the revision it last loaded or saved. `SaveAsync` re-reads `rev` inside the SQLite transaction and throws `StoreConflictException` on mismatch (same contract as the web localStorage CAS). The headless SMS path uses its own instance (`CreateSibling()`) and replays the idempotent ingest once on conflict. UI path verified: `AppState.WriteAsync` catches `StoreConflictException` (LastSaveFailure = Conflict) and reloads on ExternalChange. Tests: new `tests/Wafra.Host.Tests` (6 tests, all pass, in CI): conflict in both interleavings, first-run double writer, 3 concurrent writers × 15 load-mutate-save loops with retry (no lost update), legacy schema upgrade |
| W19 | high | UI+Host | Headless ingest ignores the save result, still raises ExternalChange and shows "captured" | Explicit persistence outcome; notify only after commit; retry path without raw text | UI: Fixed (review-2). `IngestSmsAsync` returns `SmsIngestOutcome(Saved, Status, Notification)`; on a failed write the state is rolled back to the pre-ingest snapshot (reload if something else changed meanwhile), Notification = null, no Saved/Changed events; paste/link show "Couldn’t save this message". Test: SmsReview2Tests.HeadlessFailedSaveRollsBackAndReturnsNoNotification. Host: Fixed (review-2). `SmsIngestHost` uses `IngestSmsAsync(..., CaptureOrigin.Receiver)` and shows the notification / raises ExternalChange only when `Saved` (ExternalChange only for pending/auto_added). On failure it retries once within the same goAsync window: replay on freshly loaded state, SMS text held only in memory, idempotent by fingerprint + `CaptureTxId`. Then it gives up and logs the exception type or status only. Share target → `IngestSharedSmsAsync(null, text, CaptureOrigin.Shared)`. Notification Undo button → `UndoCaptureFromNotificationAsync(txId)` |
| W20 | high | MCP | Ledger replace and audit append aren't atomic → committed write without an undo record; retry duplicates | Op id + ledger change + undo metadata in one commit (or WAL journal); idempotent retry | Fixed (review-2): verified (Save then AppendAudit were two steps; no retry dedupe). Every write now gets a GUID op id; its journal entry (records, post-write versions, undo data, original result) is stored in the ledger envelope (`mcpJournal`, ignored by the app importer) and committed by the same atomic replace. The audit log is re-derived from the journal (informational). Retries: optional `requestId` returns the original result; an identical write within 10 s is deduped. Tests: crash after replace and before audit → restart, retry and undo work, exactly one posting (`JournalAndUndoSafetyTests`). |
| W21 | high | MCP | Undo of an MCP debt soft-deletes later app repayments; budget undo ignores later edits | Record the post-write version; refuse undo if changed or has dependants | Fixed (review-2): verified (DeleteDebt cascaded to app repayments; budget undo restored blindly). The journal records post-write UpdatedAt versions, including dependants the MCP touched. Undo refuses and changes nothing if a record was edited or deleted since, if a debt has any live repayment, or if the budget is no longer the amount the MCP set; the error lists the conflicting records and devices. Tests: app repayment, budget re-edit, tx edit, own pay→debt chain. |
| W22 | high | Core | Merge keeps the new biweekly anchor but the older NextDate cursor → postings stay on the old fortnight | Merge schedule config separately from posting progress; recompute next occurrence from the winning anchor/StartsOn | Fixed (review-2): LWW picks the whole rule; NextDate rebuilt from posted occurrences (rec_<id>_<date>) on the winner's schedule; RemainingCount loses unseen posts |
| W23 | high | Host | FCM auto-init generates a token at launch, before opt-in | Disable FCM auto-init (manifest/plist); enable only after consent | Fixed (review-2). Android manifest meta-data `firebase_messaging_auto_init_enabled=false` and `firebase_analytics_collection_enabled=false`; iOS Info.plist `FirebaseMessagingAutoInitEnabled=NO` and `FIREBASE_ANALYTICS_COLLECTION_ENABLED=NO`. `FcmBridge` sets `AutoInitEnabled=true` only on opt-in; on opt-out it unsubscribes, sets it false and deletes the token. Never-opted-in users never touch FCM. Verified in the merged manifest of an FCM build (temporary dummy google-services.json, deleted): both meta-data present with value false, no competing entry. iOS: not compiled (no Mac) |
| W24 | medium | UI | External `wafra://undo-capture/<id>` link reverses a posting without confirmation | Confirmation sheet for external undo links | Fixed (review-2). External `wafra://undo-capture/<txId>` opens a confirmation sheet (amount, wallet, merchant, date; Undo / Keep it). Direct undo only from the in-app toast or `AppState.UndoCaptureFromNotificationAsync(txId)` (host-verified notification action). Tests: SmsTests.PasteApproveRememberThenAutoAdds (Keep, then Undo), SmsReview2Tests.NotificationActionUndoesDirectly |
| W25 | medium | Core+Host | SMS receivedAt is UTC but parsed as local wall time → wrong day around midnight / month end | Convert to the device/ledger time zone before inferring the date; keep UTC for the fingerprint | Fixed (review-2) in Core: IClock.LocalZone (default TimeZoneInfo.Local); receivedAt converted before date inference; fingerprint stays UTC. Host: verified, no change needed. The receiver passes `DateTimeOffset.FromUnixTimeMilliseconds(min PDU TimestampMillis)` (UTC instant) straight to `IngestSmsAsync`. Nothing in the host formats or converts it |
| W26 | medium | Core | Variable-income periods overlap: one receipt clears two adjacent weekly/biweekly check-ins | Non-overlapping periods or occurrence-linked receipts | Fixed (review-2): disjoint periods (monthly = calendar month; weekly/biweekly = [occ − 3 d, next − 3 d)); one receipt clears one check-in |
| W27 | medium | Core | Safe-to-spend can pick a payday from an exhausted finite source | Shared finite-schedule iterator respecting the remaining count/backlog | Fixed (review-2): shared PendingOccurrences iterator (remaining count + backlog) used by safe-to-spend, bills reserve and the bill notifications |
| W28 | medium | Core+UI | Catch-up can change state (cursor advance, auto-pause) without posting; startup saves only when posted > 0 | Return StateChanged; persist whenever the cursor or pause changed | UI: Fixed (review-2). Startup and resume call `CatchUpRecurring` and save whenever StateChanged (the "posted" toast still needs a posting). Test: SmsReview2Tests.StartupSavesWhenCatchUpChangesStateWithoutPosting Core: Fixed (review-2). CatchUpRecurring → CatchUpResult(Posted, StateChanged); PostDueRecurring kept as a wrapper; WafraSession saves on StateChanged. Tests: Review2Tests.W28_*. |
| W29 | medium | Host | Subscribed FCM topic lives only in memory → opt-out or language change after a restart leaves stale topic subscriptions | Persist the last subscription or reconcile all known topics | Fixed (review-2). `FcmBridge` persists the subscribed topic in Preferences (`wafra.fcm.topic`). The first sync per process reconciles: opted in → unsubscribe every known topic except the wanted one, then subscribe; opted out with a persisted topic → unsubscribe both topics, auto-init off, delete token, clear the preference. A failure keeps the preference, so the next reschedule retries |
| W30 | medium | Host+CI | Default Android release includes RECEIVE_SMS (WafraSms defaults true) → Play declaration risk | Play build defaults to WafraSms=false; explicit SMS variant; merged-manifest assertion per variant | Fixed (review-2). `WafraSms` now defaults to false (= Play build, no SMS permission); the direct/sideload APK uses `-p:WafraSms=true`. CI job `android` builds both (`wafra-android-play`, `wafra-android-apk-sms`) and asserts with `aapt2 dump permissions`: Play has no SMS permission; SMS has RECEIVE_SMS and no READ_SMS; neither has exact alarms. Verified locally with the same aapt2 command on the Debug APKs of both variants (Play: no SMS permission; SMS: RECEIVE_SMS only; no exact alarms). A local Release publish was stopped by the OS for low memory, so the Release check runs in CI. docs/SMS-CAPTURE.md and RELEASE-ANDROID.md updated |

Open device checks (not code findings): iOS notification delegate ownership between Plugin.LocalNotification and Firebase Messaging (taps from foreground, background and terminated) on a signed build.
Reviewer notes: no raw-SMS write/log found in the ingestion path; no Firebase config or PEM in the tree; .NET tests not run by the reviewer (no SDK); the JS suite needs app/core.js, which was not in this archive.

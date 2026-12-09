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

## Review 3: ChatGPT re-review of the review-2 fixes, commit a28497f (2026-12-09)

**Fixed:** W16, W17, W22, W23, W24, W25, W27, W28, W30.

**Partially fixed:**

| ID | Remaining gap |
|---|---|
| W18 | Same-instance reload/save interleaving, see W31. **Fixed (review-3)** with W31 (Host). |
| W19 | A retry routed to the live UI can reuse a stale snapshot after a conflict. **Fixed (review-3):** verified. `AppState.IngestSmsAsync` reloads on a conflict before returning Saved=false (UI), so the host's single retry (`SmsIngestHost`, same receiver window) always runs on a fresh snapshot and revision, whether the live UI or the headless path handles it. The headless path loads its own snapshot and raises ExternalChange only after its scope is disposed. |
| W20 | The derived audit append can still throw after commit; an unkeyed retry after 10 s, or a keyed retry after eviction, can post again. **Fixed (review-3):** verified. The audit append after the commit is wrapped and can never fail the write; only the exception type goes to stderr, and the log is rebuilt from the journal on the next start. Keyed retries after eviction are covered by W36. The unkeyed 10 s dedupe is documented as best-effort in every write tool description and in MCP.md, and clients are told to send a `requestId`. Test: `W20_AuditAppendFailure_NeverFailsTheCommittedWrite_AndIsRebuiltOnStart`. |
| W21 | The edit guard compares UpdatedAt only, not (UpdatedAt, DeviceId). **Fixed (review-3):** verified. The journal records (UpdatedAt ticks, DeviceId) for every touched record, and undo refuses unless both match. Core exposes no EntityVersion, so the two fields are compared directly. Test: `W21_Undo_ComparesDeviceToo_NotOnlyUpdatedAt` (same tick, other device). |
| W26 | The check-in records today's date without identifying which occurrence was confirmed, see W32 |
| W29 | First opt-in enables auto-init before persisting consent. **Fixed (review-3)** with W34. |

The JS suite ran in the reviewer's environment: 261/261.

**New findings:**

| ID | Sev | Owner | Finding | Fix direction | Status |
|---|---|---|---|---|---|
| W31 | high | Host+UI | Stale snapshot passes CAS: a UI reload updates the store's `_knownRev` before AppState installs the state, so an old snapshot saves with the new revision and overwrites a headless capture | Bind the expected revision to the loaded snapshot and pass it explicitly to save; serialize reload with mutation; test the same-instance interleaving | Open (Host+UI). Core part done (review-3): IWafraStore.LoadAsync → StoreSnapshot(State, Revision); SaveAsync(state, expectedRevision) CAS returning the new revision; InMemoryWafraStore + WafraSession carry the revision with the snapshot. Tests: StoreRevisionTests. Host: Fixed (review-3). `SqliteWafraStore` and `LocalStorageWafraStore` hold no mutable known revision any more. `LoadAsync` returns `StoreSnapshot(state, revision)`; `SaveAsync(state, expectedRevision)` compares it inside the SQLite transaction or the cross-tab-locked localStorage CAS, and returns the new revision. 0 = nothing stored; legacy SQLite rows (rev 0/NULL) and legacy pre-envelope web values read as revision 1 (web snapshot revision = envelope rev + 1). Reset leaves nothing stored (SQLite renames the files; web copies the value to `.corrupt.<ts>`, then removes the key), so the next save expects 0. The ForceOverwrite sentinel is removed. The headless SMS path uses the normal DI store with its own snapshot. Tests (`tests/Wafra.Host.Tests`, 8/8): `Stale_snapshot_is_refused_even_after_an_unpublished_reload_on_the_same_store` (snapshot r1; headless commits r2; a reload reads r2 but does not publish; saving the old snapshot → StoreConflictException; the capture survives), both conflict orders with reload + replay, first-run double writer, 3 concurrent writers × 15 on ONE store instance (no lost update, final rev = 46), legacy upgrade, reset → expect 0. UI: Fixed (review-3). AppState keeps `_rev` with the State it installed (init/reload load + install under the save lock), every write passes the revision of the snapshot it mutated (captured when the save is requested; a reload in between → refused as a conflict, no write), stores the returned revision; drafts keep their base revision; ResetAsync → 0; IngestSmsAsync reloads on conflict before returning Saved=false. No use of the store's internal revision. Tests: StoreRevisionTests (stale snapshot vs another writer, save queued behind a reload, headless ingest conflict → reload → retry saves). |
| W32 | high | Core+UI | Late check-in of variable income (Friday for Monday pay) books Friday, leaves Monday due, and allows a second income tx | Persist the confirmed occurrence; idempotent on (sourceId, occurrenceDate) | Core: Fixed (review-3). A check-in confirms one occurrence: LogVariableIncome(s, ruleId, occurrence, amount, receivedDate?, walletId?, note?) books tx id rec_<ruleId>_<occurrence> (OccurrenceId), idempotent (second confirm updates or no-ops, a deleted one is restored); VariableIncomeReceived / briefing / notifications check that id, not date windows; tx.Date = receipt day. Legacy overload → CurrentVariableOccurrence (latest unconfirmed ≤ day, else the next). brief_income_check and the income notification carry occurrence (ISO). Also closes the W26 remainder. UI: pass the occurrence from the card. Tests: Review2Tests.W32_* UI: Fixed (review-3). IncomeCheckCard always calls the occurrence overload with the occurrence shown ("Did you receive Design work for 7 Dec?"), receivedDate = today; already-confirmed occurrences are skipped; `wafra://income/<id>?occurrence=` (or `date=`) and the briefing `occurrence` param focus that occurrence. Note: Core's income DeepLink has no occurrence yet; without it the card uses the latest unconfirmed one (still explicit, never the legacy overload). Test: Review3Tests.LateCheckInConfirmsMondayOnceOnFriday. |
| W33 | high | Core | Merge reconciliation uses the latest posting across both schedule phases as the watermark, so a winner-phase occurrence is skipped and an old-phase post can consume an installment | Reconcile occurrence identities against the winning schedule; define the effective date of a phase change; test both orders with a gap and a finite count | Core: Fixed (review-3). Reconciled by occurrence identity: NextDate = first winner-schedule occurrence ≥ the winner's NextDate whose rec_<id>_<date> is not posted (live or deleted); RemainingCount −= posts the winner's side never had (set difference, so idempotent). Deviation from the suggested effective-date rule (accepted by the CEO): each device keeps RemainingCount in step with its own posts, so the only posts the winner has not counted are the ones it never saw; every such post (old or new phase, live or deleted) consumes exactly one installment and no effective date is needed. The effective-date exception would leave unseen old-phase posts uncounted, e.g. a 6-payment biweekly loan posting 7 times (test scenario). Tests: Review2Tests.W33_* (both orders × gap/no gap, finite count, re-merge no-op) |
| W34 | medium | Host | Interrupted first FCM opt-in can leave auto-init on after opt-out; the iOS token-delete error is swallowed | Persist consent and pending cleanup separately; always disable auto-init on withdrawal; propagate and retry deletion errors | Fixed (review-3). `FcmBridge` keeps three Preferences keys: `wafra.fcm.consent`, `wafra.fcm.cleanup` and `wafra.fcm.topic`. Opt-in persists consent (and clears cleanup) BEFORE `AutoInitEnabled = true`. Withdrawal (any state other than "never opted in") persists cleanup=true and consent=false first, ALWAYS sets auto-init off, unsubscribes the known topics (best effort), and ALWAYS deletes the token, even with no recorded topic. Android `DeleteToken()` is awaited; the iOS `DeleteToken` error is now propagated. Only on success are cleanup and topic cleared; otherwise `RetryPendingCleanupAsync()` (MainPage start) and every reschedule retry it. Also fixed: opt-in now also requires a non-empty plan (Core returns an empty plan when Settings → Notifications is off). Before, a user with the master toggle off but OS permission granted stayed subscribed. Compiled in an FCM build (temporary dummy config, deleted); iOS not compiled (no Mac). |
| W35 | medium | Core+UI | Content-only fingerprint for shared SMS merges two genuine identical payments forever | Use a bank reference when present; otherwise show the previous capture and let the user confirm "separate payment" | Core: Fixed (review-3). SmsParser.Reference (Ref/Ref No/Txn ID/Transaction no/رقم المرجع/رقم العملية…, must contain a digit); non-receiver fingerprint = ReferenceFingerprint(sender, ref, amount, currency) when present, else ContentFingerprint. Duplicate → SmsIngestResult.ExistingCapture; IngestSms(…, origin, forceSeparate: true) stores a new capture with SeparateFingerprint(base, n). PendingCapture.Reference stored. UI: show the existing capture + "separate payment". Tests: Review2Tests.W35_* UI: Fixed (review-3). A duplicate shared/pasted/link SMS shows "You already added this message on <date> (<amount> · <merchant>)" with "This is a separate payment" → re-ingest with forceSeparate (text only in the toast closure). Test: Review3Tests.DuplicatePasteShowsEarlierAndAllowsSeparatePayment. |
| W36 | medium | MCP | A requestId evicted after 500 journal entries becomes executable again; results are kept for only 50 | Retain request ids much longer (compact) and refuse evicted/expired keys instead of re-executing; document retention | Fixed (review-3): verified (keys lived only in the 500 entries). The journal now keeps a separate compact `requests` set (requestId, typed and raw fingerprint, op id, timestamp) for 10,000 keys or 180 days, with full results for the last 50 only. A remembered key whose result was evicted returns `replayed: true` with the op id and a "result no longer available" note, and never re-executes. A key past the retention (still listed, or pruned to a hash in `expiredKeys`, capped at 50,000) is refused with `[err_request_expired]`. Tests: `W36_KeyWhoseResultWasEvicted_ReplaysWithoutReExecuting`, `W36_KeyOlderThanRetention_IsRefused_BeforeAndAfterPruning`. |
| W37 | medium | MCP | The idempotency fingerprint normalizes all args numerically, so notes like "AB C" and "ABC" collide | Typed, structured fingerprint: amounts as amounts, dates as dates, text preserved | Fixed (review-3): verified (`Money.NormalizeDigits` stripped all whitespace, so "AB C" = "ABC"). Each tool now fingerprints a canonical JSON of the resolved request: amounts as decimal values (Arabic digits and expressions evaluated), dates as yyyy-MM-dd (default today), and categories, wallets, members, goals and debts as resolved ids. Notes and person names stay exact (trim + Unicode NFC only). A raw exact-argument fingerprint is kept for keyed retries whose names no longer resolve. Test: `W37_Fingerprint_KeepsNotesExact_ButCanonicalizesAmounts` ("AB C" ≠ "ABC"; "٣٫٥" + "قهوة" + 2026-12-08 = "3.5" + "cat_coffee" + "today"). |

**Release verdict (reviewer):**
- **Play closed test, SMS off:** conditional GO with disposable ledgers only, pending W32 and W33. Check the upload-signed AAB for restricted permissions and keep FCM off while W34 is open. **Host (review-3):** the CI `android` job now also builds the Play **AAB** and fails if its base manifest declares any SMS/MMS/WAP-push or exact-alarm permission. The protobuf manifest's permission strings are listed with `unzip | tr | grep`, so no bundletool download is needed, and a sanity assertion requires POST_NOTIFICATIONS to be found. Verified locally on Debug AABs: the Play AAB lists DUMP (profile installer receiver), INTERNET, POST_NOTIFICATIONS, RECEIVE_BOOT_COMPLETED, VIBRATE; the `-p:WafraSms=true` AAB adds RECEIVE_SMS (and BROADCAST_SMS on the receiver) and is correctly flagged. The CI step runs on the upload's Release AAB; the signing in CI uses the debug key, but permissions do not depend on signing.
- **Sideload SMS APK:** NO-GO for real bank SMS until W31 is fixed. Acceptance test: deliver an SMS while the app is opening, enter a manual expense during reload, kill the process, and after restart both entries exist exactly once.

## Review 4: ChatGPT re-review, commit 5dd06ac (2026-12-09)

**Verdicts on earlier findings:**

| ID | Verdict |
|---|---|
| W18 | Fixed |
| W19 | Fixed |
| W20 | Fixed |
| W21 | Partial: budget undo skipped the version check. **Fixed (review-4):** budgets now also compare (UpdatedAt, DeviceId); test 40→55→40 refuses undo |
| W26 | Fixed |
| W29 | Fixed |
| W31 | Fixed |
| W32 | Fixed |
| W33 | Partial (remaining gap: W38, fixed in review-4) |
| W34 | Fixed |
| W35 | Fixed |
| W36 | Partial: once the 50,000-hash cap evicts a key it can run again, but docs promised unconditional expiry. **Fixed (review-4):** guarantee documented exactly in docs/MCP.md and every write tool (last 10,000 keys replayed; next 50,000 refused with err_request_expired; older untracked, clients must not reuse keys). Opaque keys have no sound unconditional rule |
| W37 | Fixed |

**New findings:**

| ID | Sev | Owner | Finding | Fix direction | Status |
|---|---|---|---|---|---|
| W38 | high | Core | A finite schedule can end one payment early: the merge charges an already-posted occurrence (the 15th) once, then catch-up meets that existing post, creates nothing but decrements again, finishes on the 22nd and omits the 29th | One owner of installment consumption: once reconciliation has charged an existing occurrence, catch-up advances past it without decrementing | Fixed (review-4). `CatchUpRecurring` consumes an installment only when it creates the post; an occurrence that already has a record (live or deleted) is skipped for free, since whoever created it or the merge (`ReconcileRecurringCursors`) already settled its count. ReviewFixTests.ExistingOccurrenceAdvancesWithoutPosting now expects the count unchanged. Tests: Review4Tests.W38_* (both merge orders, with and without reopen between catch-ups: exactly 8, 15, 22, 29, then inactive) |
| W39 | high | MCP | Upgrading a ledger from a28497f could re-execute a committed keyed write: old request ids lived only in journal entries and the new receipts list loaded empty | Backfill receipts on load under the file lock; never re-execute a legacy key | Fixed (review-4): legacy keyed entries become legacy receipts under the file lock; same-argument retry replays, different arguments refused with the original op id; test with a hand-built prior-format ledger |
| W40 | medium | Core | A migrated legacy check-in (random id, Tx.Occurrence) and a canonical confirmation `rec_<rule>_<occ>` from another offline device both survive the merge (matched by id): two incomes for one occurrence | Reconcile live variable-income confirmations by (RecurringId, Occurrence) after the merge and in Migrate; keep one deterministically, tombstone the other with a fresh version | Fixed (review-4). `ReconcileVariableConfirmations` runs after every merge/restore and in Migrate. Per (rule, occurrence) group with more than one live income tx that includes the canonical id: keep the canonical id with the receipt (amount, date, wallet, member, note) of the newest member by CompareVersion; tombstone the rest; changed records get a fresh version so the result propagates; the content is the same whichever device merges first. Groups without a canonical tx (two check-ins from an old build, possibly genuine partial receipts) are left alone. Tests: Review4Tests.W40_* (both directions × which receipt is newer, wallet credited once, propagation back, Migrate single-ledger case) |
| W41 | medium | MCP | The fingerprint hashed omitted wallet/member as empty while posting used the defaults, so naming the defaults on retry booked twice | Resolve effective wallet and member once for both fingerprint and posting | Fixed (review-4): resolved once like Core (goal/debt writes use their own wallet); test omitted then explicit = one posting |

## Review 5: ChatGPT re-review, commit 782bfd2 (2026-12-09)

**Verdicts on earlier findings:**

| ID | Verdict |
|---|---|
| W21 | Partial: legacy journal entries without a Device fall back to ticks (see the W21 row below) |
| W33 | Fixed |
| W36 | Fixed |
| W38 | Fixed |
| W39 | Fixed |
| W40 | Fixed |
| W41 | Fixed |

**New findings:**

| ID | Sev | Owner | Finding | Fix direction | Status |
|---|---|---|---|---|---|
| W21 | medium | MCP | Remainder: legacy journal entries without a Device fall back to comparing ticks only | For pre-device-tracking records, allow automatic undo only when provably untouched | Fixed (review-5): undo of a legacy record is automatic only if UpdatedAt ticks match, DeviceId is the MCP's own device, and every stored field equals what the MCP wrote (from the op's original result, compared by value); otherwise refused with 'predates device tracking; reverse it by hand' and the reason; a missing stored result also refuses. Current-format records keep the full (UpdatedAt, DeviceId) check. Tests: W21_Legacy_* in JournalAndUndoSafetyTests |
| W42 | medium | Core | Safe-to-spend under-reserves after a household merge. In the W38 fixture on Dec 7 (payday Dec 30) the 15th is already posted with a future date and 3 installments are left to create (8th, 22nd, 29th). The forecast spends its 3 slots on the 8th, 15th and 22nd, and the balance as of the 7th excludes the future 15th, so it reserves 60 instead of 80 | Project existing future postings and still-to-create occurrences separately, once per occurrence id; apply RemainingCount only to dates that need a new post | Fixed (review-5). New shared iterator `UpcomingOccurrences(s, r)` → `ScheduledOccurrence(Date, Posted)`, with the same rule as catch-up (W38): a date with an existing record is yielded as Posted and does not consume RemainingCount. `PendingOccurrences(s, r)` now takes the state; the bill notifications and the payday search use it. Safe-to-spend reserves (1) live expense Tx / goal deposits already recorded with a date after today and before payday, at their own amount, and (2) occurrences that still need a post before payday, once each. Test: Review4Tests.W38_* now asserts, before catch-up, a reserve of 80 and a daily allowance of 39.130 ((980 − 80) / 23) |
| W43 | high | Core | Re-importing an old backup can overwrite a later receipt edit: ReadPayload migrated the incoming document before the LWW comparison, and W40 reconciliation copied a newer legacy duplicate onto the incoming canonical record and stamped it with the current import time, so importing the same untouched backup the next day beat a local correction made in between | Compare the original incoming versions first, reconcile only the merged result, and derive the reconciliation version deterministically from the participating records | Fixed (review-5). Migrate no longer reconciles an incoming payload (only a ledger being loaded); MergeChecked reconciles the merged draft. Reconciled records get UpdatedAt = max(UpdatedAt of the group) + 1 tick and DeviceId `reconcile` (`WafraService.ReconcileDeviceId`), never the wall clock, so every device computes identical records and re-importing the same backup is a no-op. Test: Review4Tests.W43_* (import, local correction, re-import next day → the correction survives and the wallet is credited once; further import + merge leave the ledger byte-identical; an independent import yields the same version) |

## Review 6: ChatGPT re-review, commit 10472b4 (2026-12-09)

**Verdicts on earlier findings:**

| ID | Verdict |
|---|---|
| W21 | Partial: legacy comparison omitted Source, CaptureId, Occurrence. **Fixed (review-6):** legacy undo replays the op through WafraService on a scratch ledger copy and compares EVERY persisted JSON field by value (except id/updatedAt/deviceId/deleted; created within the op's time window); unprovable cases refuse with 'reverse it by hand'. New MCP writes set Source 'mcp'. Tests: W21_Legacy_SameTickSameDevice_DifferingOnlyInSource_IsRefused, W21_Legacy_EveryPersistedTxField_IsCompared, W21_Legacy_EveryPersistedCategoryField_IsCompared (reflection-driven) |
| W42 | Fixed |
| W43 | Fixed |

**New findings:**

| ID | Sev | Owner | Finding | Fix direction | Status |
|---|---|---|---|---|---|
| W44 | high | Core | A deleted future income can still become the next payday: the occurrence-id set includes tombstones (correct for preventing re-posts), but payday selection took the first future occurrence without checking that its recorded tx is live. A merged cursor in front of a deleted future salary shortens the horizon to a payment the user removed and overstates the daily allowance | Three states (Missing, PostedLive, PostedDeleted): keep tombstones for duplicate prevention, exclude them from payday selection, and use a live advance posting's actual receipt date | Fixed (review-6). `UpcomingOccurrences` yields `ScheduledOccurrence(Date, OccurrenceState State, DateOnly? RecordDate)` with `OccurrenceState { Missing, PostedLive, PostedDeleted }` (`Posted` kept as a computed property). Catch-up and the reserve still skip any record, live or deleted. Payday = the earliest of: Missing occurrences after today, at their schedule date; PostedLive occurrences, at the record's own date when that is after today (a post dated today or earlier is already in the balance). PostedDeleted is never a payday. Tests: Review6Tests.W44_* (deleted Dec 20 salary → payday Jan 20, 44 days, the tombstone still blocks a re-post; advance posting dated Dec 18 → payday Dec 18; a post already received → Jan 20) |
| W45 | high | Core | Different reconciled amounts can get identical LWW versions: two devices with the same older canonical receipt reconcile different newer legacy receipts (380 / 390) carrying the same UTC tick; both canonical rows became (tick + 1, "reconcile"), merge skips equal versions, and the devices diverge permanently | Derive the synthetic DeviceId tie-breaker from the winning participant's full version and stable identity; identical inputs must still produce identical output (W43 stays green) | Fixed (review-6). Reconciled records get DeviceId = `ReconcileDeviceIdFor(winner)` = "reconcile:" + the first 16 hex chars of SHA-256(winner.Id, winner.UpdatedAt UTC ticks, winner.DeviceId), replacing the constant `ReconcileDeviceId` with `ReconcileDevicePrefix`. Distinct winners order deterministically; identical inputs give identical records (W43 test updated and green). Test: Review6Tests.W45_* (two devices, different same-tick receipts, independent reconciliation, simultaneous two-way exchange: identical canonical amount, version and wallet balance on both; a further exchange is a no-op) |

## Review 7: ChatGPT re-review, commit 1370396 (2026-12-09)

**Verdicts on earlier findings:**

| ID | Verdict |
|---|---|
| W21 | Fixed |
| W44 | Partial: see W44-rem |
| W45 | Partial: see W45-rem |

**New findings:**

| ID | Sev | Owner | Finding | Fix direction | Status |
|---|---|---|---|---|---|
| W44-rem | high | Core | The payday search still stopped at the first future Missing occurrence of a rule. On Dec 7, with Dec 20 missing and January's salary already posted with a Dec 18 receipt date, it returned Dec 20 | Compute independently the minimum of the next Missing schedule date and ALL qualifying future live receipt dates, across every income rule | Fixed (review-7). `SafeToSpend` payday = min of two independent sets over every fixed (non-variable) income rule: (1) per rule, the first Missing occurrence after today (PostedLive/PostedDeleted occurrences are skipped; backlog consumes the remaining count, W27); (2) every live income Tx of such a rule whose id is an occurrence id `rec_<rule>_<date>` and whose own date is after today, scanned from the ledger directly (so an advance posting of any occurrence counts, even one beyond the iterator's remaining count). Tombstones never count. Test: Review6Tests.W44_FutureReceiptOfALaterOccurrenceIsThePaydayEvenWhenAnEarlierOneIsMissing (expects Dec 18 / 11 days; a second rule on the 15th then wins with Dec 15) |
| W45-rem | high | Core | Two exports reconciled by the OLD build (constant DeviceId "reconcile") can carry the same canonical id and the same ticks with different amounts. Merge keeps local on equal versions, so they never converge | A deterministic conflict rule for equal-version records with different content, applied in the general LWW compare | Fixed (review-7). `CompareVersion` (used by every MergeList, the Members merge, the W33 winner side and reconciliation) orders by UpdatedAt, then DeviceId, then (new) `ContentHash` = lowercase hex SHA-256 of the record's canonical JSON (stored camelCase JSON, object keys sorted ordinally at every level, compact), higher wins. Equal content gives 0, so an equal version stays a no-op; the hash is only computed on a full version tie. Test: Review6Tests.W45_LegacyReconciledExportsWithEqualVersionsConvergeByContentHash (two legacy-reconciled exports loaded by the new build, exchanged both ways: identical amount, version and wallet balance; antisymmetric compare; a further exchange changes nothing) |
| W46 | (see review) | UI | See ChatGPT review #7 | | Fixed (review-7): AdSense removed from Wafra.Web; strict CSP (script-src 'self' 'wasm-unsafe-eval', no inline scripts, no import map via WasmFingerprintAssets=false; SW registration moved to js/sw-register.js); DemoAdHost (DemoAdPlaceholder false in the repo) is the only web ad host and makes no network request; Privacy & ads row native-only; tests cover the CSP, no ad scripts, placeholder, hidden row. CEO browser check: the app boots under the CSP with zero cross-origin requests, and the service worker installs and activates. |
| W47 | high | Host | Release runbooks still said "No ads / no collecting SDK" (RELEASE-ANDROID) and gave pre-ads App Privacy guidance (RELEASE-IOS), contradicting ADS.md | One authoritative disclosure table; runbooks link to it; check against the merged manifest and the SDK privacy manifests | Fixed (review-7). `docs/ADS.md` → "Store disclosures (authoritative)": Play (Contains ads, Advertising ID, target audience 18+ only so the Families policy does not apply, Financial features = budgeting only, Data safety per data type with collected/shared/optional/purposes, encrypted in transit) and Apple App Privacy (per data type: purposes, linked, tracking), plus the privacy-policy content and app-ads.txt. Checked against the Play build's merged manifest (aapt2: INTERNET, ACCESS_NETWORK_STATE, POST_NOTIFICATIONS, RECEIVE_BOOT_COMPLETED, VIBRATE, the AndroidX dynamic-receiver permission, and from the ads SDK WAKE_LOCK, FOREGROUND_SERVICE, AD_ID, READ_BASIC_PHONE_STATE; no SMS) and the `PrivacyInfo.xcprivacy` shipped in Jc.GMA.iOS 12.10.0 and Jc.UMP.iOS 2.7.5 (this corrected the earlier ADS.md text: Device ID, Advertising Data, Product Interaction and Coarse Location are *linked*; Device ID is the only tracking type). RELEASE-ANDROID §4 and RELEASE-IOS §6 now hold only a link plus non-data answers; NOTIFICATIONS.md's FCM section no longer says builds without Firebase collect nothing |
| W48 | medium | Host | ATT could be scheduled twice (startup + consent-info update); CanRequestAds() is not "form dismissed"; flag set before a 500 ms delay; no active-state check; callback status ignored | One ATT owner after current-session UMP completion and an active app; retry while NotDetermined; set the flag only on a determined result | Fixed (review-7). `MauiAdsPrivacy` is the single owner of the consent sequence: `UseAdMob(automaticallyAskForConsent: false)`, and it runs UMP itself on app activation (lifecycle: Android OnResume, iOS OnActivated/SceneOnActivated), retrying after an update failure or form error. The session is complete only on a real outcome of this request (form dismissed, or info updated asynchronously with no form); the plugin's synchronous "stored consent" event raised inside the call is ignored. ATT: requested only when the session is complete, CanRequestAds, status NotDetermined and `UIApplication.ApplicationState == Active`; one request in flight (interlocked); the callback status is used: determined → never asked again, NotDetermined → retried on the next activation. After the form a 750 ms settle delay precedes the first attempt (a miss just retries) |
| W49 | medium | Host | Late fill expanded a zero-height row under the tab bar, moving the nav buttons up and putting the ad where they were | Stable reserved space while ads are eligible; computed anchored adaptive height; neutral background + "Ad" label; never collapse/expand on fill; remove only at app start | Fixed (review-7). `MainPage.xaml`: slot hidden by default; when shown it is a fixed stack: 1 px separator, 14 dp "Ad"/"إعلان" label row, banner host with a fixed HeightRequest, grey #f3f4f6, inside the safe area. `AdBannerController`: if consent stored by an earlier session allows ads at app start, the slot is reserved in the first layout with the height from the SDK's own anchored-adaptive function for the screen width (the size the plugin requests; app is portrait-only); otherwise no space, and when this session's UMP completes with ads allowed the slot appears once and the first request waits 2 s (the one layout change happens on an empty labelled area). Fill/no-fill never touch the height (retry back-off 1–15 min keeps the slot). Consent withdrawn mid-session: banner removed, space kept until the next start. Walkthrough on a 320×568 dp phone: banner 50 dp, slot 65 dp + bottom inset; returning user: slot present from the first frame, delayed fill = labelled empty slot then ad inside it, no-fill = same slot, tab bar never moves; first run: no slot while the consent form is up, one appearance after it, ad request 2 s later. Logic verified by reading/build only (no device run here) |
| W50 | medium | Core | `tests/core.test.js` required `tools/gen-pro-code.js` (MODULE_NOT_FOUND from a clean archive) and `app/core.js` still had `activatePro`/`isPro` | Remove Pro from the JS reference completely; tests: old Pro documents import and every feature works without an entitlement; CI runs the JS tests from a clean `git archive` export | Fixed (review-7). Removed from `app/core.js`: `makeProCode`, `validateProCode`, `proCheck`, `isPro`, `activatePro`, `limits`, `recurringLimitCheck` and every count check, `err_pro_required`/`err_pro_code`, `settings.proCode` in the default state, and Pro-code adoption on import (`fnv1a` stays: it seeds the demo). `migrate`/`importJSON` drop the same legacy keys as the .NET core (`proCode`, `pro`, `isPro`, `proLicense`, `license`, `licenseKey`, `proUntil`, `entitlement`). `tools/gen-pro-code.js` (and the empty `tools/`) deleted; README/SPEC/ARCHITECTURE updated. New `free` test group: no Pro/limit API or error codes; 12 of every entity (wallets, members, recurring, goals with auto-deposit, debts, assets, loans), unarchive/reactivate, CSV/JSON export, all without an entitlement; an old Pro document (valid legacy code + `proUntil` + `entitlement`) migrates and imports with its data and without the fields; a household merge never adopts a partner's legacy code. CI (`dotnet.yml`, test job): new step "JS reference tests from a clean git archive" (`git archive HEAD` extracted to `$RUNNER_TEMP`, then `node tests/core.test.js` there). Follow-up (review-7, same item): the prototype UI `app/app.js` no longer calls any Pro/limit API (Pro page, More-menu entry, PRO badges, free-plan notes, the CSV gate and the 'Unlock Pro' error action removed; an unknown More sub-page falls back to the menu); `app/i18n.js` lost every `pro_*`, `err_pro_*`, `unlock*` and free-plan string (en/ar key sets still identical, 368 each); unused Pro CSS removed; `app/sw.js` CACHE_VERSION bumped to v3. Headless check (stub DOM, demo ledger with a legacy proCode): all five tabs and every More sub-page render without errors and both CSV exports download. `docs/PRD.md` section 6 rewritten for the free, ad-supported model |
| W51 | low | Host | App id and banner id fell back independently (mixed test/production pair possible); `_AdIsTest` checked only the banner | Choose the ids as a pair; `-p:WafraPublicRelease=true` in the CI store steps makes a missing/malformed production id fail the build | Fixed (review-7). `Wafra.App.csproj`: `_AdAndroidProdOk`/`_AdIosProdOk` = Release and both ids match the regexes; both prod or both test; `_AdIsTest` = the pair in use for the platform built. `WafraPublicRelease=true`: error `WAFRA_ADS` if the pair is not valid, and if Configuration ≠ Release; otherwise Release keeps the warning. CI: `workflow_dispatch` input `store_release`; the three Android publish steps pass `-p:WafraPublicRelease=$WAFRA_PUBLIC_RELEASE` (true on a `v*` tag or a store_release run, false otherwise, so ordinary pushes without secrets stay green). Verified with `msbuild -getProperty` (Debug → test pair; Release both valid → prod pair, IsTest false; app only / malformed banner → test pair) and the target (public + one id → error; public + both → ok, generated IsTest=false; public + empty secrets → error; public + Debug → error; non-public Release without ids → warning) |

## Review 8: ChatGPT re-review, commit 21e6e19 (2026-12-09)

**Release verdicts:**

| Track | Verdict |
|---|---|
| Household pilot (including imports from older builds) | GO |
| Play closed test and sideload SMS build | GO for controlled testing |
| Write-enabled MCP upgrades | HOLD (W52) |
| First public release with ads | HOLD (W51, W53; iOS also W48 and the device run) |

**Verdicts on earlier findings:**

| ID | Verdict |
|---|---|
| W44 | Fixed |
| W45 | Fixed |
| W46 | Fixed |
| W47 | Fixed |
| W49 | Fixed (moving tap target) |
| W50 | Fixed |
| W48 | Partial: see W48-rem |
| W51 | Partial: see W51-rem |

**New findings:**

| ID | Sev | Owner | Finding | Fix direction | Status |
|---|---|---|---|---|---|
| W48-rem | medium | Host | Startup consent and Settings → Privacy & ads shared the plugin's dismissal event: Settings could open the privacy options form while startup was Requesting, and any dismissal completed startup | Serialize both flows with one gate; tag each dismissal with the flow that opened the form | Fixed (review-8). `MauiAdsPrivacy` has one gate `_flow` (None / Startup / Options, interlocked). Startup takes it on activation only when no form is open; `ShowPrivacyOptionsAsync` waits for the startup flow to settle (`_startupSettled`, up to 5 min, then returns without opening) and then takes the gate as Options before opening the form; it releases it after its own dismissal/error/timeout. Every plugin event is attributed to the owner: a dismissal completes startup only when the gate is Startup (and state Requesting); under Options it only ends the Settings call; form/update errors retry startup only under Startup; 'info updated' outside startup raises ConsentChanged. The startup request is never started while the options form is open. Build-verified on Android and iOS (no device run here) |
| W51-rem | medium | Host | Google's public sample ids matched the production regexes, so passing them explicitly passed the public gate with IsTest=false | Reject the sample publisher id for either member of a production pair; tests | Fixed (review-8). The four production regexes are now `^ca-app-pub-(?!3940256099942544)\d{16}[~/]\d{10}$`, so the sample publisher id never counts as production for either member: a normal Release gets the test pair with IsTest=true (and warning WAFRA_ADS), `WafraPublicRelease=true` fails with an error that names the sample id. New CI step 'AdMob ID gate self-test' (android job, target only, fake ids, no secrets): public build with the literal sample ids must fail; normal Release with them must give `_AdIsTest=true`; a public build with a well-formed non-sample pair must pass and generate `IsTest = false`. Commands run locally: public + Android sample pair → error, exit 1; public + iOS sample pair → error, exit 1; public + real app id + sample banner → error; Release + Android sample pair → `_AdIsTest=true`, `_AdAndroidProdOk=false`; Release + iOS sample pair → `_AdIsTest=true`; public + fake valid pair → 0 errors, `IsTest = false` |
| W52 | high | MCP | Undo must also compare ContentHash: since W45, different content can win under equal ticks and DeviceId, so (UpdatedAt, DeviceId) alone no longer proves a record is unchanged | Compare `WafraService.ContentHash` (or the full version plus hash) before undoing | Fixed (review-8): every touched-record version in the MCP journal stores the post-write WafraService.ContentHash (the pinned review-8 canonical hash); undo requires ticks, device and hash to match, so content replaced by a merge under the same version is refused. Pre-hash entries go through the rebuild-and-compare-every-field path (which now also replays source). Tests: W52_MergeWithSameIdTicksDevice_ButDifferentAmount_IsNotUndone, W52_UntouchedRecord_UndoWorks, W52_PreHashEntry_GoesThroughTheRebuildComparison |
| W53 | medium | Host | Losing ad eligibility after an early slot reservation doesn't remove the banner or cancel retries | Re-check on session completion even after a cached-consent reservation; on loss clear the banner and cancel retries, keep the height; re-check before delayed creation and every retry | Fixed (review-8). `AdBannerController` subscribes to `SessionConsentCompleted` whenever the session is not complete yet, also when the slot was reserved from cached consent; on completion a reserved slot goes through `SyncEligibility`. Loss of eligibility (session result or privacy options) → `StopAds`: banner removed, the scheduled retry / delayed first request cancelled, no more requests, slot and height kept for this session (next start does not reserve it). `CreateBanner` re-checks `CanRequestAds` immediately before every creation (first, delayed first, each retry) and stops if it is false; a failure callback after stop schedules nothing. Eligibility regained via privacy options resumes the banner in the same slot |

**Core follow-up (review-8, CEO request): ContentHash cross-platform stability.** The review-7 hash serialized via System.Text.Json and hashed that text. Culture was already safe (System.Text.Json is invariant; dates use invariant `yyyy-MM-dd`; enum names are pinned with `JsonStringEnumMemberName`), but three things could differ between devices: decimal scale (`3.50` and `3.5` hashed differently), string escaping (it came from the runtime's encoder, whose escape set may change between .NET versions), and a property added in a newer build (a new default-valued field changed every record's hash, so old and new builds could pick different winners). `ContentHash` now hashes `WafraService.ContentCanonicalJson(e)`, built by Core itself from the JSON values:
- keys sorted ordinally, compact;
- numbers parsed invariantly and normalized (`3.50` → `3.5`, `-0` → `0`);
- strings escaped by Core: only `"`, `\` and U+0000–U+001F (as `\u00xx`); Arabic, emoji and `<`/`&`/`+` are written raw;
- default-valued properties omitted (null, false, 0, "", [], all-default objects) (superseded by W54, Review 9: only null/absent is omitted; 0, false and "" are kept, and the literal hash was re-pinned);
- the version fields `updatedAt`/`deviceId` excluded.

Tests in `Review8Tests`:
- `ContentHash_IsPinnedToALiteralValue` pins both the canonical text and the SHA-256 of a fixed Arabic/emoji/escape sample Tx. The hash was also computed independently with Node's crypto from the same canonical text.
- `ContentHash_DoesNotDependOnCulture` runs under en-US, ar-JO, de-DE, fr-FR, tr-TR and invariant.
- `ContentHash_IgnoresDecimalScaleVersionFieldsAndDefaults` covers decimal scale, version fields, explicit defaults vs absent, tombstones and a JSON round trip.

**Restore semantics regression found while doing this, fixed (review-8).** Review 7 put the content tie-break in the general compare, which also changed restore (`ImportJson`). An equal stamp (e.g. unversioned JS-prototype records, MinValue/"") then took the higher hash instead of the documented "backup's copy wins". `DataTests.ImportsJsPrototypeBackup` only passed by hash luck and failed once the hash changed. Merges now use `MergeCompare`:
- household merge: the full `CompareVersion` (stamp, then ContentHash; both sides converge);
- restore: the stamp only, so an equal stamp keeps the backup's copy.

Test: `Review8Tests.Restore_EqualStampAlwaysTakesTheBackupCopy_HouseholdUsesTheContentHash`. `CompareVersion` itself is unchanged and remains what the W52 undo check should use.

## Review 9: ChatGPT re-review, commit f7a8885 (2026-12-09)

**Verdicts on earlier findings:**

| ID | Verdict |
|---|---|
| W48 | Partial at f7a8885 (Host); see the W48 row below for the review-9 fix |
| W51 | Fixed |
| W52 | Fixed |
| W53 | Fixed |
| Restore equal-stamp tie (review-8 Core follow-up) | Fixed |
| ContentHash stability (review-8 Core follow-up) | Partial: see W54 |

**Findings:**

| ID | Sev | Owner | Finding | Fix direction | Status |
|---|---|---|---|---|---|
| W48 | medium | Host | The Settings timeout released gate ownership while its native form could still be open, so a late dismissal could be credited to a later flow | Ownership lasts until the native form ends; guard for a plugin that never reports | Fixed (review-9): Settings keeps the consent gate until the privacy-options form's own dismissal or error event (ReleaseOptionsGate). The 10-minute caller timeout only stops the await; the gate stays with Settings, startup can't take it, and the late dismissal is still credited to Settings. If the form never opens, the gate is released at once. Guard ReleaseOrphanedOptionsGate on each activation releases it only if the caller gave up and no form can be presented (iOS: nothing presented over the key window's root; Android: the showing activity is destroyed, finishing or not current). A restart starts with a free gate. Android and iOS compile 0/0; no device run |
| W54 | high | Core | `ContentCanonicalJson` omitted both null and numeric 0 (and false / ""). For `Recurring.RemainingCount`, null = repeat forever and 0 = stop, and import accepts both: two otherwise identical active rules with equal stamps hashed equal, each household kept its local copy, and at the next due date one posted the bill while the other deactivated | (1) Never canonicalize different meanings the same: keep 0, false and "", omit only absent/null. (2) Forward compatibility by rule and test: a property added after hash schema v1 must be absent on a fresh record; a reflection test pins the v1 property list. (3) Audit every entity for null-vs-default collisions. (4) Re-pin the literal hash and verify it independently. (5) MCP journal hashes follow (it calls `WafraService.ContentHash`) | Fixed (review-9), pending re-review. See the notes below |

**W54 fix notes (Core):**
- **Canonical form.** Only null/absent properties are omitted; 0, false, "", [] and {} are kept.
- **Round-trip normalization.** The record is first normalized by one JSON round trip through its own type. A value that the importing side replaces by an initializer (`Note` null → "", `Loan.CatId` null → "cat_loan") then hashes the same on the exporting and the importing device. Without this, keeping "" would split their hashes.
- **Hash schema v1.** `Review9Tests.HashSchemaV1_PropertyListIsPinned` pins the JSON property list of all 14 entity types, plus the base fields id/updatedAt/deviceId/deleted.
  - It fails if a v1 property is removed or renamed.
  - It fails if a new property appears in the JSON of a freshly constructed record. A new property must be nullable with a null default, or `[JsonIgnore(Condition = WhenWritingDefault)]` like `Recurring.Variable`.
  - New entity types are checked the same way.
- **Re-pin.** The literal test now pins `"deleted":false` in the canonical text, with SHA-256 `333d8423…ec90b9a7`, recomputed independently with Node crypto.
- **Tests.**
  - `W54_RemainingCountNullVsZero_HashDifferently_AndHouseholdsConvergeBothWays`: equal stamps give different hashes; after a two-way exchange both sides converge on RemainingCount, Active and NextDate; a further exchange is a no-op; at the next due date both post the same number of bills, with equal balances, and they stay converged after the next exchange.
  - `W54_NullAndTypeDefaultNeverCanonicalizeTheSame` covers every collision in the audit.
- **Results.** Core 327, MCP 59, JS 261.

**Null-vs-default audit (every SyncEntity).** Only nullable properties can collide; for non-nullable ones, absent and the default read back identically.

| Property | null means | default means | Collided before W54 |
|---|---|---|---|
| Recurring.RemainingCount (int?) | repeat forever | 0: stop / deactivate | yes (the W54 case) |
| Recurring.PausedReason (string?) | not paused by the system (`is null` checks in Plans/Money) | "": paused without a reason | yes |
| PendingCapture.Balance (decimal?) | balance unknown (SMS had none) | 0: balance is zero | yes |
| Asset.PurchaseValue (decimal?) | unknown purchase price | 0: got it for free (gain = full value) | yes |
| Asset.Value (decimal?) | not given (gold: computed from grams × price) | 0: worth nothing | yes |
| Asset.Grams / Asset.Karat (decimal? / int?) | not a gold asset / not given | 0 | yes (0 is invalid for gold, so mostly theoretical) |
| Goal.AutoMonthly (decimal?) | no automatic deposit | 0: treated as none by AddGoal, but stored distinctly | yes (same meaning today) |
| Recurring.Type (TxType?) | goal recurring (no tx type) | "expense" | no (enums are strings) |
| Category.Kind (CategoryKind?) | not migrated yet | "daily" | no (enums are strings) |
| Optional dates: Tx.Occurrence, Goal.Deadline, Debt.DueDate, Recurring.Anchor/StartsOn, Asset.Date | none | no default value (non-null dates are strings) | no |
| Optional ids and texts: CatId/ToWalletId/WalletId/MemberId/GoalId/LoanId/RecurringId/CaptureId/TxId/RuleId/SuggestedCatId/Reference/SenderRef/Merchant/CardLast4/Icon/Created/Source/Lender/Phone/Sender/Note | none | "" | yes in form, but "" and null mean the same for these (Note/Phone/Lender/Loan.CatId are restored by the round-trip normalization) |
| Non-nullable decimals and ints (Category.Budget 0 = no budget, Wallet.OpeningBalance 0, Recurring.Day 0 = Sunday, amounts) | n/a | absent ≡ 0 after a round trip | no |
| Non-nullable bools (Deleted, Archived, Closed, Active = true default, SmsSender.Enabled = true default, Recurring.Variable) | n/a | absent ≡ default after a round trip | no |

**Rule for future builds.** Any new field with a meaningful null must stay nullable with a null default. Its non-null values, including 0, false and "", are always hashed.

## Review 10: ChatGPT re-review, commit 477a8cf (2026-12-09)

**Verdicts on earlier findings:**

| ID | Verdict |
|---|---|
| W54 | Fixed |
| W48 | Partial at 477a8cf; Fixed (review-10), see the row below |

**New findings:**

| ID | Sev | Owner | Finding | Fix direction | Status |
|---|---|---|---|---|---|
| W48 | medium | Host | Orphan-release heuristic could free the consent gate while the privacy-options form was still open (Android activity alive; iOS key-window/root check) | Remove the heuristic: gate held until the form's own terminal callback or a process restart; no deadlocks | Fixed (review-10): ReleaseOrphanedOptionsGate and its presence checks removed. The Settings gate is released only from the form's own dismissal or error event, or at once if ShowPrivacyOptionsForm throws; a restart starts with a free gate. The 10-minute caller timeout only ends the await. While Settings holds the gate, startup consent waits for the next activation, ad eligibility keeps its last state, and a second press returns at once. Settings waits at most 5 minutes for a running startup flow. Android and iOS compile 0/0; Host 8/8; no device run |
| W55 | medium | MCP | f7a8885 journal hashes carry no schema and use the old algorithm, so undo falsely refused untouched pre-upgrade writes | Store the hash schema; compare hashes only for the current schema, otherwise rebuild | Fixed (review-10): every new journal version stores HashSchema (= WafraService.HashSchemaVersion, 2) next to Hash. Undo compares the hash only when the stored schema is current; no hash, no schema or another schema go through the rebuild-and-compare-every-field path. Tests: W55_NewEntriesRecordTheCurrentHashSchema, W55_OldAlgorithmHashWithoutSchema_UntouchedRecord_UndoWorks, W55_OldAlgorithmHashWithoutSchema_EditedRecord_IsRefusedNamingTheField, W55_DifferentHashSchema_GoesThroughTheRebuild. MCP 63/63 |
| W56 | high | Core | Mixed-build household merges can disagree on money: the content-hash tie-break changed between f7a8885 and 477a8cf, so for the same equal-stamp pair one build keeps 380 and the other 390. No build has shipped, so compatibility with f7a8885 isn't needed, but this must never happen silently again | Version the merge format: `hashSchema` in every export, a `HashSchemaVersion` constant in Core; household merge refuses a missing or different schema with a translatable error; restore stays allowed for any schema; document the bump rule and tie the pinned literal hash to the schema | Fixed (review-10). See the notes below |

**W56 fix notes (Core):**
- **Format.** `WafraService.HashSchemaVersion = 2`. `WafraBackup.HashSchema` is written as `"hashSchema": 2` by every `ExportJson` (backup and household file; `ExportJson` is the only export path).
- **Merge refusal.** `MergeHousehold` refuses a payload whose `hashSchema` is missing, different or not an integer. The error is the new `ErrorCodes.MergeVersion = "err_merge_version"` (in `ErrorCodes.All`), and the ledger is left untouched.
- **Error order.** Payload validation still runs first, so a damaged file reports `err_backup`.
- **Restore unchanged.** `ImportJson` accepts any schema, because an equal stamp takes the backup's copy.
- **Rule.** Documented in `docs/ARCHITECTURE.md` section 9: any change to `ContentCanonicalJson` must bump `HashSchemaVersion`. `Review8Tests.ContentHash_IsPinnedToALiteralValue` now also asserts `HashSchemaVersion == 2`, with a comment that the pinned canonical text and hash belong to schema 2.
- **Tests.**
  - `Review10Tests.W56_EveryExportCarriesTheHashSchema`.
  - `Review10Tests.W56_OtherOrMissingHashSchema_RefusedForHouseholdMerge_AcceptedForRestore`: the 380/390 equal-stamp fixture. Schema 1, schema 3 and a missing schema are each refused for merge with the state unchanged, and accepted for restore (the backup's 390 wins). The same file with schema 2 merges, and both phones agree on amount and balance.
  - `DataTests.ImportsJsPrototypeBackup`: a JS-prototype file has no `hashSchema`, so restore still works but household merge is now refused.
- **Results.** Core 329, MCP 63, JS 261.
- **UI.** `err_merge_version` added in EN and AR (LocStrings.g.cs); `I18nTests.CoreKeysTranslated` passes.

## Review 11: ChatGPT re-review, commit 803b55a (2026-12-09)

**Verdicts on earlier findings:**

| ID | Verdict |
|---|---|
| W48 | Fixed |
| W55 | Fixed |
| W56 | Partial: the reverse direction was open (see below) |

**Findings:**

| ID | Sev | Owner | Finding | Fix direction | Status |
|---|---|---|---|---|---|
| W56 (reverse) | high | Core | New exports still used envelope `version: 2` and `app: "wafra"`. The f7a8885 reader (Data.cs:122/486) accepts that envelope, ignores `hashSchema`, and merges with its old tie-break | Make every new export use an envelope that old readers already reject; keep restoring older envelopes; prove it against the actual old reader logic | Fixed (review-11). See the notes below |
| W57 | medium | MCP | Legacy undo ignored an unversioned digest and tolerated a -1..+5 s `created` window, so a same-version replacement changing only `created` could be tombstoned | Verify the genuine historical digest and keep the reconstruction check | Fixed (review-11): for a non-null hash with no schema (f7a8885-era) or schema 1, undo needs BOTH the record's digest under the frozen schema-1 algorithm (LegacyContentHashV1, ported verbatim from f7a8885 and pinned to 9bace74b…) AND the field-by-field rebuild to match; otherwise it refuses. No hash: rebuild path. Schema 2: direct compare. Any other schema: refused. Fixtures use genuine schema-1 digests; mutation check confirms the created-window test catches the gap. MCP 66/66 |

**W56 reverse-direction fix notes (Core and JS prototype):**
- **Old readers checked.** f7a8885, 477a8cf and 803b55a: `ReadPayload` rejects unless `app == "wafra"` and `1 ≤ version ≤ StateVersion (2)`. The JS prototype at those commits (`app/core.js:1191`) uses the same rule. Neither looks at `hashSchema`.
- **New envelope.** `WafraService.EnvelopeVersion = 3`, separate from `StateVersion` (`state.version` stays 2, so stored ledgers and `PeekVersion` are unaffected). `ExportJson` and `WafraBackup` write `version: 3` plus `hashSchema: 2`.
- **.NET reader.** Restores envelopes 1–3, with or without `hashSchema`, so backups from earlier builds and from the JS prototype still restore. Envelope 4+ is still `err_backup`. Household merge still requires `hashSchema == 2` in any accepted envelope (`err_merge_version`).
- **Proof against the actual old code.**
  - `Review11Tests.W56_OldReadersRejectEveryNewExport` keeps a verbatim, test-only copy of the f7a8885 envelope check (with the commit named) and of the JS rule. It asserts both reject every new export, and that the same file with `version: 2` would have been accepted.
  - Run manually, outside the repo: the f7a8885 `src/Wafra.Core`, extracted with `git archive` and compiled, rejects a new export for both `ImportJson` and `MergeHousehold` (`err_backup`, "envelope") and accepts it once relabelled as envelope 2. The f7a8885 `app/core.js` rejects it for both `importJSON` and `mergeHousehold` (`err_backup`).
- **Opposite-direction fixture kept.** `Review10Tests.W56_OtherOrMissingHashSchema_RefusedForHouseholdMerge_AcceptedForRestore` (380/390).
- **New reader test.** `Review11Tests.W56_NewReaderRestoresEveryEnvelopeVersion_HouseholdStillRequiresTheHashSchema`. `DataTests.ExportImportRoundTrip` now expects envelope 3, hashSchema 2 and state version 2.
- **JS prototype.**
  - `readPayload` accepts envelopes 1–3 (`ENVELOPE_VERSION = 3`). A real .NET export (generated by `ExportJson`, with and without tombstones) restores with identical wallet balances.
  - `mergeHousehold` refuses a file carrying `hashSchema` or envelope 3, with the new `err_merge_version` (in `ERROR_CODES`, EN+AR strings in `app/i18n.js`), because the prototype doesn't implement the hash-schema-2 tie-break. JS-to-JS household files (envelope 2, no `hashSchema`) still merge.
  - New JS test group "envelope v3 (.NET export, W56)".
- **Docs.** `docs/ARCHITECTURE.md` section 9 is updated: envelope 3, why, the old-reader proof, and when to bump `EnvelopeVersion`.
- **Results.** Core 331, MCP 66, UI 51, JS 267 (also from a clean `git archive`), headless prototype check clean.

## Review 12: ChatGPT re-review, commit b1452e3 (2026-12-09)

**Verdicts on earlier findings:**

| ID | Verdict |
|---|---|
| W56 | Fixed |
| W57 | Fixed |

**New findings:**

| ID | Sev | Owner | Finding | Fix direction | Status |
|---|---|---|---|---|---|
| W58 | medium | MCP | 477a8cf wrote untagged schema-2 digests; the W57 branch treated every untagged digest as schema 1, so untouched 477a8cf writes were falsely refused | For an untagged digest, accept a match under either known algorithm plus the rebuild | Fixed (review-12): an untagged digest is accepted only if the round-tripped record matches it under the frozen schema-1 port OR the current schema-2 ContentHash (still pinned 333d8423…), AND the field rebuild matches. Explicit 1 accepts schema 1 only, explicit 2 is a direct compare, unknown schemas are refused. The schema-2 alternative applies only while CurrentHashSchema == 2. Tests: W58_Untagged477a8cfDigest_UntouchedRecord_UndoWorks, W58_Untagged477a8cfDigest_EditedAfterJournaling_IsRefused (note edit and created +2 s; record and file untouched), W58_ExplicitSchema1_DoesNotAcceptASchema2Digest. MCP 70/70 |
| W59 | high (JS restore) | Core/JS | A native .NET export includes tombstones (`deleted: true`). The JS prototype imported a deleted record as a live row and counted it in wallet arithmetic (app/core.js:444, :1231). Repro: an envelope-3 file with a zero-opening wallet and one DELETED 10 JOD expense restores in JS as -10 JOD | Apply native tombstones by id in every collection: never import a deleted record as live; a tombstone that matches a local live record removes it; refuse the whole file before changing state if a collection can't honour it. Add a native-format fixture generated by .NET `ExportJson` with a no-drift test, and assert final balances for an empty and a populated destination | Fixed (review-12). See the notes below |

**W59 notes:**
- **Why the review-11 check missed it.** That check exported a scratch ledger that had no deleted records. "With and without deleted records" only toggled `ExportJson(includeDeleted)`, so both files had the same content. `tests/core.test.js` only relabelled a JS-generated file as envelope 3, and JS files never contain tombstones. Neither check exercised a tombstone.
- **Reproduced first.** A real .NET export of ChatGPT's case (zero-opening Cash, one deleted 10 JOD expense: native balance 0) restored in the JS prototype as -10. On the new fixture, the committed b1452e3 `core.js` gives Cash -28.25 / Bank 600 instead of the native -3.25 / 620: it counts the deleted 10 JOD expense, the deleted 15 JOD loan to Zaid and the deleted goal contribution.
- **JS fix (`app/core.js`).**
  - **Splitting tombstones.** `readPayload` separates tombstones (`deleted: true`) from live records in every prototype collection (categories, wallets, tx, recurring, goals, goalTx, debts, debtPayments, loans, assets) and in `settings.members`. A tombstone is never imported or validated as a live record. One id both live and deleted in a file is `err_backup`.
  - **Applying them.** `importJSON`/`mergeHousehold` now merge into a draft, then `applyTombstones` removes every local record whose id the file deletes. The prototype deletes by removal and has no deleted flag.
  - **Refusing conflicts.** If a removed record is still referenced by a surviving record, the whole file is refused with the new `err_tombstone_conflict`, and the state is unchanged because the draft isn't committed. The reference table covers: wallet ← tx/recurring/goals/goalTx/debts/debtPayments/loans; category ← tx/recurring/loans; goal ← goalTx/recurring; debt ← debtPayments; recurring ← loans; loan ← recurring. A member is refused if it is the current member, the last member, or used by a tx/recurring.
  - **Result.** It returns `{added, updated, removed}`.
  - **Strings.** EN+AR for `err_tombstone_conflict` in `app/i18n.js`. `app/sw.js` cache bumped to v4.
- **Native fixture.** `tests/Wafra.Core.Tests/Fixtures/native-export-tombstones.json` is generated by `WafraService.ExportJson`: envelope 3, hashSchema 2, tombstones in tx (the 10 JOD case), goals, goalTx, recurring, debts and assets.
  - `Review12Tests.W59_NativeTombstoneFixture_IsGeneratedByExportJson_AndHasNotDrifted` regenerates it deterministically (fixed clock and device id, random ids remapped to `fx_*`) and fails if the checked-in copy differs. `WAFRA_REGEN_FIXTURES=1` rewrites it on purpose.
  - The same test checks the native balances (Cash -3.25, Bank 620) and the .NET restore into an empty and a populated destination.
- **JS tests (group "native .NET export with tombstones (W59)").** They read the same fixture.
  - Empty destination: native balances, no tombstone imported in any collection, and the deleted recurring never posts.
  - Populated destination that still has the pre-deletion copies plus a local-only expense: native balances minus the local 1.5 JOD coffee, with the tombstoned goal, goalTx, recurring, debt and asset removed. A re-import changes nothing.
  - A tombstoned goal still used by a local contribution is refused with `err_tombstone_conflict` and the state is unchanged.
  - A member tombstone is applied; one id both live and deleted gives `err_backup`.
- **Results.**
  - Tests: Core 332, MCP 70, UI 51, JS 286.
  - JS also passes from a clean archive of the working tree, including the new untracked fixture: a tree built from a temporary index, so the real index and refs are untouched.
  - `node --check` passes on `app/*.js`, and the headless prototype check is clean.
  - The fixture must be committed together with the code: CI's `git archive HEAD` step reads it.

## Review 13: ChatGPT re-review, commit 42a5c78 (2026-12-09)

**Verdicts on earlier findings:**

| ID | Verdict |
|---|---|
| W58 | Fixed |
| W59 | Partial at 42a5c78. **Superseded (review-13):** the JS prototype no longer emulates native tombstones; it refuses native files (see W60–W62) |

**New findings (JS prototype `app/`, triggered only by native .NET files):**

| ID | Sev | Owner | Finding | Fix direction | Status |
|---|---|---|---|---|---|
| W60 | high | Core/JS | JS catch-up re-posted a recurring occurrence that a native tombstone deleted (250 rent re-posted, balance 620→370, installment consumed) | Decision: the JS prototype is not a shipped product. Refuse native files instead of emulating them | Fixed by refusal (review-13) |
| W61 | high | Core/JS | Tombstone filtering bypassed the currency check: a USD file with only a deleted tx imported into a JOD ledger and copied its USD opening balance | Refuse native files; also apply the native currency rule to prototype-to-prototype imports | Fixed by refusal (review-13), plus the currency rule |
| W62 | medium | Core/JS | A live record referencing a parent present only as an incoming tombstone was kept (a rule pointing at a missing wallet) | Refuse native files | Fixed by refusal (review-13) |

**Review-13 notes:**
- **JS (`app/core.js`, rebuilt from the pre-W59 b1452e3 version).**
  - **Refusal check.** `readPayload` checks `isNativeBackup(data)` right after the `app` check, before anything else, and refuses with the new `err_native_backup`. A file is native if it has any of: envelope version ≥ 3, `hashSchema`, `settings.deviceId`, or any record (in any array of the state, or `settings.members`) carrying `updatedAt`, `deviceId` or `deleted`. This covers `importJSON` and `mergeHousehold`; the state is untouched.
  - **Removed.** All W59 code (tombstone split, `applyTombstones`, the draft commit, `err_tombstone_conflict`) and the review-11 JS paths (`ENVELOPE_VERSION` 3 restore, the `err_merge_version` household branch), so there is no half-supported mode. `importJSON`/`mergeHousehold` are again a plain validate-then-merge of prototype files.
- **W61 also existed for prototype-to-prototype files, now fixed.** The old JS rule only refused a currency mismatch when both sides had transactions, so a USD file with wallets only merged its USD opening balances into a JOD ledger. Now it matches native `CanChangeCurrency`: another currency is adopted only if the destination has no tx/recurring/goals/goalTx/debts/debtPayments/loans/assets, no wallet opening balance, no category budget and no gold prices. Otherwise `err_currency`, state untouched.
- **Strings.** EN+AR `err_native_backup` in `app/i18n.js`; the `err_merge_version` strings were removed (en/ar still 369 keys each). `app/sw.js` cache bumped to v5.
- **Repro fixtures.** ChatGPT's three repros are generated by .NET `ExportJson`, checked in, and guarded against drift (`WAFRA_REGEN_FIXTURES=1` rewrites them):
  - `native-export-tombstones.json` (rent tombstone, Review12Tests);
  - `native-usd-tombstone-only.json`;
  - `native-wallet-tombstone-live-rule.json`. The native app has no wallet-delete operation, so the tombstone is stamped directly, like a damaged or foreign file.

  The drift check is `Review13Tests.W60_W62_NativeReproFiles_AreGeneratedByExportJson_AndHaveNotDrifted`.
- **Native Core restores the same files correctly** (`Review13Tests`):
  - W60: the deleted rent never posts; balances are Cash -3.25 / Bank 620.
  - W61: refused (`err_currency`, untouched) into a JOD ledger with data; a financially empty ledger adopts USD with Bank 100 and no live tx.
  - W62: native Core accepts the file, because a household merge can legitimately produce a live child of a deleted parent. The rule on the deleted wallet is paused (inactive, with a PausedReason) at the first catch-up, posts nothing, and the deleted wallet counts nowhere.
- **JS tests.**
  - Group "native Wafra app files are refused (W60-W62)": each repro is refused for restore and household into an empty and a populated ledger, state unchanged. Each single native marker on an otherwise valid prototype file is refused. No `err_merge_version` or `err_tombstone_conflict` remains. Prototype backups still restore.
  - Group "currency rule = native CanChangeCurrency": a USD wallets-only file into a JOD ledger with data is refused for restore and household, state unchanged; a budget alone counts as data; an empty ledger adopts USD.
  - The old "future version 9 → err_backup" test now expects `err_native_backup` (envelope ≥ 3); envelope 0 is still `err_backup`.
- **Results.** Core 336, UI 67, JS 295 (also from a clean archive of the working tree including the new untracked fixtures). `node --check` passes on `app/*.js`; the headless prototype check is clean.

## Review 14: ChatGPT re-review, commit 527b002 (2026-12-09)

**Verdicts on earlier findings:**

| ID | Verdict |
|---|---|
| W59 | Fixed (superseded by the native-file refusal, review-13) |
| W60 | Fixed |
| W61 | Fixed |
| W62 | Fixed |

**New findings (privacy wording audit, EN and AR; the public release with ads was on hold until these were fixed):**

| ID | Sev | Owner | Finding | Fix direction | Status |
|---|---|---|---|---|---|
| W63 | high | UI/docs | "WhatsApp: nothing leaves until you press Send", but opening the reminder already hands the wa.me URL (phone, name, amount, currency, due date) to WhatsApp or the browser | Reword | Fixed (wording): "opening WhatsApp passes the phone number and the reminder draft (name, amount, due date) to WhatsApp, or to your browser. You choose whether to send it." |
| W64 | high | UI/App/Web | "Delete all data" left recovery copies (`wafra.net.v1.corrupt.*`, `.unsaved`, `wafra.db3.corrupt-*`), share temp files and notification schedules | Purge every Wafra-controlled copy, then write the fresh ledger; tests for both stores | Fixed (code + wording) |
| W65 | high | Web | The web entry passed a `?link=` query (reaching the static host) to the general deep-link handler, which accepts `wafra://sms` with message text | Allowlist on Web, fragment instead of query, tests; disclose ordinary request info | Fixed (code + wording) |
| W66 | medium | UI/docs | SMS inventory omitted the bank-reported balance, the transaction reference and the dedup fingerprint | Name them; "does not save the original SMS text in your data" | Fixed (wording) |
| W67 | medium | UI/App | Windows/Mac Catalyst got the browser wording ("no ads" was used to mean "web") | Choose wording by host capabilities, distinct desktop variant, tests | Fixed (code + wording) |
| W68 | medium | UI/docs | FCM wording did not match the conditions | OS permission + non-empty reminder plan; off = unsubscribe + token cleanup, may finish later online | Fixed (wording) |
| W69 | low | UI/docs | "change any time" overclaim (UMP decides when the form is offered); in-app text not labelled as a summary; full policy not reachable | "review the available choices"; label summary; one shared bilingual policy source with a match test | Fixed |

**Review-14 notes:**
- **W64 purge.** New `IDeviceDataPurge` (Wafra.UI, default no-op). `AppState.ResetAllAsync` runs it under the save lock after the typed confirmation and BEFORE writing; on success the revision is reset to 0 and the fresh ledger is a first-run save; on failure `err_storage`, nothing written, data kept.
  - App (`MauiDeviceDataPurge`): `SqliteWafraStore.PurgeAllAsync` closes the db and deletes `wafra.db3`, `-wal`, `-shm`, `-journal`, every `wafra.db3.corrupt-*` (other files untouched); `Cache/share/`; `sms-allowlist.json`; `LocalNotificationCenter` CancelAll + ClearAll; `FcmBridge.SyncTopicAsync(null)` (no-op without `WAFRA_FCM`; offline, the persisted cleanup flag finishes it later).
  - Web (`WebDeviceDataPurge`): `LocalStorageWafraStore.PurgeAllAsync` removes every `wafra.*` and `wafra-store:*` key (ledger, `.unsaved`, `.corrupt.*`, `wafra.notif.v1`, lease keys) via the new JS `storageKeys()`; throws if storage can't be listed. JS `notifClear()` stops timers and closes shown reminders.
  - Side fix: `SqliteWafraStore.GetDbAsync` now closes the connection if opening an unreadable file fails (Windows kept the file locked, so Reset/Purge could not move or delete it).
  - `WafraWebJs` moved to its own file so Host.Tests can link the web store.
- **W65.** Both service workers open `scope + '#link=' + …` (fragment). `WebLaunchLink` (Wafra.UI) rebuilds a link from validated parts: screens home/add/recurring/debts/loans/budget(s)/goals/income/wallets/tx/settings/notifications/help, ids `[A-Za-z0-9_-]{1,64}`, settings pages notifications/household only, parameters only `add?type=expense|income` and `income/<id>?occurrence=yyyy-MM-dd`. Anything else (sms, capture, undo-capture, amount/text/note parameters, other schemes) is refused. `WebNotificationService` reads only the fragment (`FromUrl`) and sanitizes `OnNotificationLink` too; the `QueryValue` helper is gone. MAUI deep links are unchanged.
- **W67.** `HostPrivacyProfile` (storage kind, reminder kind, ads, push announcements, device backup, uninstall erases): Web (browser storage/reminders, no ads), `Phone(FcmBridge.IsEnabled)` for Android/iOS, `Desktop` for Windows/Mac Catalyst (app storage, no reminders, no ads, computer backups). Registered by each host; `AddWafraUI` defaults to Web. `PrivacyPanel` picks every host-specific line from it.
- **W69.** One bilingual source: `src/Wafra.UI/Resources/privacy-policy.{en,ar}.md` (embedded, `WithCulture="false"` so `.ar.`/`.en.` aren't treated as satellite resources). `PrivacyPolicy` parses it (headings, bullets, paragraphs, bold), and the panel renders it under "Read the full privacy policy". docs/PRIVACY.md holds it verbatim between `<!-- policy:xx:begin/end -->` markers. Owner placeholders stay in the docs header, not in the shared text. The panel starts with "This is a summary…".
- **Tests.**
  - Host: `DeleteAllDataPurgeTests` (SQLite: files deleted, unrelated file kept, revision 0, no old name in any remaining file, a blocked store is unblocked; localStorage: every Wafra key removed, foreign key kept, revision 0, key classifier, unlistable storage throws). SQLite classes are in one non-parallel collection (`ResetPool` is process-wide and crashed the host when run in parallel).
  - UI:
    - `PrivacyClaimTests` adds the policy/docs match (EN, AR), the policy content checks for W63/W64/W65/W66/W68/W69 (no "any time"), the `WebLaunchLink` refusals (sms text, amounts, capture, traversal, foreign schemes) and accepted reminder links, fragment-not-query, and a source check of both service workers and `WebNotificationService`.
    - `PrivacyScreenTests` covers Web, Phone, Phone+FCM and Desktop in EN and AR.
    - `DeleteAllDataTests` checks that the purge runs before the first-run save and that a failed purge writes nothing.

## Review 15 (ChatGPT, commit 3f8369c)

**Verdicts:** W63, W65, W66, W69 fixed; W67 and W68 fixed for the summary/disclosure; W64 partially fixed (stale writers, partial failure, web reminders, SMS temp file → W70–W73). JS suite 295/0 (reviewer-run); C# by source inspection.
**Release verdicts:** Play closed test GO (controlled); sideload SMS GO (controlled); real-ledger household pilot conditional GO (don't rely on Delete all data for offboarding until W70–W71); write-enabled MCP GO; first public release with ads HOLD.

| ID | Sev | Owner | Finding | Fix direction | Status |
|---|---|---|---|---|---|
| W70 | high | Core/UI/App/Web | Reset reused revision numbers: a stale tab or SMS sibling holding a pre-reset snapshot at rev 1 could save the deleted ledger back over the fresh one (reproduced on the web store) | Ledger generation ID checked with the revision on every save | Fixed: `gen` in SQLite column and web envelope; `SaveAsync(state, rev, gen)`; legacy data loads as `legacy`; new generation on first run / Delete all data / recovery reset |
| W71 | high | UI/App | SQLite deleted first; a later cleanup failure returned Rejected while the UI kept showing the deleted ledger | Persisted "deletion in progress" marker, resume on start, distinguish partial from unchanged | Fixed: `StagedDeviceDataPurge` (marker → delete ledger → cleanup → clear marker), `ResumePendingAsync` on start, `ResetResult(Act, CleanupPending)`, `reset_unchanged` / `reset_partial` EN+AR |
| W72 | medium | Web | Reminder cleanup cleared only the calling tab's timers; plain notifications untracked; SW close errors swallowed | Broadcast reset, generation check before showing, track notifications, report errors | Fixed: BroadcastChannel `wafra-reset`, timers check stored generation, plain notifications tracked, `notifClear` returns `{ok, errors}` |
| W73 | low | App | `sms-allowlist.json.tmp` survived purge | Delete both under the writer's lock | Fixed: `SmsAllowlistFile` |
| W74 | low | docs/UI | Policy: reminder links carry more than "the screen"; "reminders scheduled on your device" though desktop has none; "erases everything" | Precise wording EN+AR | Fixed: link contents named; phone/web/desktop reminders; Delete all data wording incl. interrupted/unstarted cases |

**Tests:** Core 338, UI 113, Host 33, Mcp 70, JS 296 (incl. new `tests/wafra-web.test.mjs`, 29 checks with a real Node BroadcastChannel). Not tested: `MauiDeviceDataPurge` on a device; the web JS in a real browser.

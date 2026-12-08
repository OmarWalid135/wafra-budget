# External Code Review Log

**Reviewer:** ChatGPT (external) آ· **Scope:** `app/`, `tests/`, `tools/`, `scripts/`, `.github/` آ· **Spec:** [SPEC.md](../SPEC.md), v2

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

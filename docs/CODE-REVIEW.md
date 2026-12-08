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

**Reviewed revision:** `<commit sha>` · **Date:** `YYYY-MM-DD`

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

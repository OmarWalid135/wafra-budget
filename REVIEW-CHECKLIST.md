# Code Review Checklist: from the external reviewer (ChatGPT), 2026-12-08

The team builds against these. Every release is reviewed against them, at a specific commit SHA.

| # | Area | Acceptance criteria |
|---|---|---|
| 1 | **JOD money math** | Sum in integer minor units (fils), so there's no float drift. Parse input including **Arabic digits (٠–٩) and the Arabic decimal separator (٫)**. `٠٫١٠٠ + ٠٫٢٠٠` must equal exactly `0.300` JOD. Reject excess precision, malformed values, and amounts outside the safe range. |
| 2 | **Figures agree everywhere** | Each transaction's effect is defined once and reused across screens. Income 100, spent 20, 10 moved to savings → expenses 20, savings 10, funds 80. Edits and deletes update every affected figure. |
| 3 | **A failed save never looks successful** | Storage full, blocked, or malformed JSON → a clear AR/EN error, prior data and unsaved input preserved, recovery offered. Two tabs saving at once: both survive, or the second writer gets an explicit conflict. |
| 4 | **Backup, restore, migration** | A versioned JSON export restores on a fresh browser with identical balances, goals, and recurring items. **Validate the whole import before changing anything.** A damaged file or failed upgrade leaves the original data recoverable. |
| 5 | **Recurring and local dates** | Stable occurrence identity (schedule id + due date). After 3 months offline, reopening twice posts each occurrence exactly once. Test a Jan 31 start, leap February, edits to future occurrences, and an entry just after midnight in Amman. |
| 6 | **Offline startup and safe updates** | After the first online load: airplane mode → close → reopen works in both languages. An update interrupted mid-download still leaves the previous version working, with data intact. |
| 7 | **Stored XSS and privacy** | Notes, category and goal names, and imported strings are untrusted → render with `textContent`. They stay inert after save, reload, and restore. No financial data or unlock codes in URLs or telemetry (exception: the user-initiated WhatsApp reminder text). |
| 8 | **Arabic RTL / English LTR** | Full flow in each language on a narrow phone. Mixed text (`راتب Dec 2026`), negative amounts, JOD labels. Switching language mid-entry preserves the amount, date, and note. |
| 9 | **3 JOD Pro unlock** | Valid, mistyped, and modified codes work as expected offline; the code is recoverable after a browser reset. An offline client can't enforce single redemption, so the purchase wording must reflect that. |
| 10 | **S3/CloudFront and $0** | HTTPS, a private S3 origin (OAC), a stable origin, and cache rules that let new HTML and sw.js be discovered. Verify free-tier eligibility. A billing alarm is not a spending cap. |

**Release gate:** enter expenses offline in Arabic → close → reopen after an update → restore the backup on a second device → balances agree to the fils, and the next recurring payment appears exactly once.

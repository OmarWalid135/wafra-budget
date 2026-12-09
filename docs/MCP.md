# Wafra MCP server (`Wafra.Mcp`): use Wafra from Claude and other AI assistants

`src/Wafra.Mcp` is a small **local** [Model Context Protocol](https://modelcontextprotocol.io/) server. It lets an MCP client
(Claude Desktop, Claude Code, or any other MCP client) **read and analyze** your Wafra data, and, only if you allow it, **add records**
such as expenses, income, transfers, goal savings, debts and budgets.

- **Stage 1 (this release): local stdio server.** It runs on your own computer and works on one Wafra JSON file (a backup exported from the
  phone or web app). There is no cloud, no account and no cost. The server never connects to the network itself.
- It uses Wafra's own engine (`Wafra.Core` / `WafraService`), so balances, budgets, the Today briefing, goal status and validation match
  the app exactly.
- The file it reads and writes is a normal **Wafra backup** (`{app:"wafra", version, exported, state}`). You can import it back into the
  phone or web app, where it merges by record id with last-write-wins (no duplicates).

> **Privacy:** when an assistant calls these tools, the results (amounts, notes, names of people and categories) are sent to that
> assistant's AI provider as part of the conversation. Only connect Wafra to an AI client you trust with that data. The server prints
> this notice to stderr on every start. It never logs amounts or notes, and it never returns debtors' phone numbers.

---

## 1. Install

Requirements: .NET 10 SDK (to build). The published server needs the .NET 10 runtime.

```bash
dotnet publish src/Wafra.Mcp -c Release -o publish/mcp
```

This produces `publish/mcp/Wafra.Mcp.exe` on Windows (`publish/mcp/Wafra.Mcp` on macOS/Linux). Command line:

```
Wafra.Mcp --ledger <path to a Wafra JSON backup/ledger file> [--allow-write] [--lang ar|en]
```

| Option | Meaning |
|---|---|
| `--ledger <file>` | Required. The Wafra JSON backup the server works on (for example `C:\Users\me\Documents\wafra\wafra.json`). |
| `--allow-write` | Turns on the write tools. Without it the server is **read-only** and the write tools are not registered at all. If the file does not exist, `--allow-write` creates a new, empty Wafra ledger (default categories, Cash and Bank wallets, JOD). |
| `--lang ar\|en` | Language of the summaries and category names in results. Default: the ledger's own language. |

## 2. Get your data in and out of the app

**Phone/web app → MCP (export):** in Wafra, open **More → Settings → Export backup**. Save the `.json` file on your computer, for example
`Documents\wafra\wafra.json`, and point `--ledger` at it. To refresh with newer phone data later, export again and replace the file. The
server re-reads the file on every call, so you don't need to restart it.

**MCP → phone/web app (import):** after the assistant adds records (with `--allow-write`), send the same file to your phone and open
**More → Household → Import partner file**. Wafra merges it by id with last-write-wins:

- records the assistant created are added once (importing the same file twice never duplicates anything);
- an undo done through the MCP is a tombstone (soft delete), so it removes the record on the phone too;
- records are stamped with the device id `mcp-<machine-hash>`, so you can tell where a change came from.

> Tip: always export a fresh backup from the phone **before** a write session, and import the result back **soon after**. Edits made on
> the phone to the same record in between are resolved by last-write-wins.

## 3. Connect an AI client

### Claude Desktop

Edit `claude_desktop_config.json` (Settings → Developer → Edit Config). On Windows it is in `%APPDATA%\Claude\`, and on macOS in
`~/Library/Application Support/Claude/`. Add an entry under `mcpServers`:

```json
{
  "mcpServers": {
    "wafra": {
      "command": "C:\\Tools\\wafra-mcp\\Wafra.Mcp.exe",
      "args": ["--ledger", "C:\\Users\\me\\Documents\\wafra\\wafra.json", "--lang", "ar"]
    }
  }
}
```

To let Claude add records, add `"--allow-write"` to `args`. Restart Claude Desktop afterwards. The Wafra tools, the `wafra://` resources
and the `monthly_review`, `can_i_afford` and `savings_plan` prompts then appear in the tools and attachments menus.

On macOS/Linux, use `"command": "/Users/me/tools/wafra-mcp/Wafra.Mcp"` and a POSIX path for `--ledger`.

### Claude Code

```bash
# read-only
claude mcp add wafra -- C:/Tools/wafra-mcp/Wafra.Mcp.exe --ledger C:/Users/me/Documents/wafra/wafra.json

# read + write
claude mcp add wafra -- C:/Tools/wafra-mcp/Wafra.Mcp.exe --ledger C:/Users/me/Documents/wafra/wafra.json --allow-write --lang ar
```

Check the connection with `claude mcp list` or `/mcp` inside Claude Code.

### Other MCP clients

Any client that supports **stdio** servers works. Give it the same command and arguments. The server speaks MCP over stdin/stdout and
writes human-readable notices only to stderr.

## 4. What the assistant can do

All amounts are in the ledger currency (the `currency` field in every result; JOD uses 3 decimals, so `1.250` = 1 dinar and 250 fils).
Dates are `yyyy-MM-dd`. Every tool returns a one-line human summary plus structured camelCase JSON. Errors come back as readable
messages with the Wafra error code (for example `[err_amount] Invalid amount ...`).

### Read tools (always on)

| Tool | What it returns |
|---|---|
| `get_overview` | Today briefing, safe-to-spend today, net worth breakdown, this month's totals, wallet balances. **Start here.** |
| `list_transactions` | Filter by `from`, `to`, `category`, `wallet`, `member`, `type`, `text` (search), `limit` ≤ 500, with totals of the matches. |
| `month_summary` | One month: income, expense, net, savings rate, by category with budgets, daily vs. monthly (fixed), by member. |
| `compare_months` | Two months side by side, per-category changes, plus a fair same-day comparison for the current month. |
| `list_wallets` | Wallets with balances, and the household members. |
| `list_budgets` | Category budgets: spent, left, % used, status ok/near/over, pace. |
| `list_goals` | Goals: saved, target, %, deadline, monthly amount needed, status (done/on_track/behind/no_deadline). |
| `list_debts` | Owed to me / I owe, outstanding, due dates, overdue days. |
| `list_loans` | Installment loans: monthly payment, installments left, remaining amount, next date. |
| `list_assets` | Gold (grams × karat × gold price), property, vehicles; value and gain; age of the gold prices. |
| `list_recurring` | Salary, bills, subscriptions, installments, auto-savings: next date, paused reason, fixed monthly in/out. |
| `list_categories` | Ids, keys, English and Arabic names, type, kind, budget. |
| `spending_insights` | Top categories, biggest expenses, daily average, month-end projection, recurring vs. variable share, anomalies (expense > 3× its category median). |
| `export_csv` | CSV text (`date,type,category,amount,note`) for a range, the same format as the app's export. |

### Write tools (only with `--allow-write`)

| Tool | Example |
|---|---|
| `add_expense` | `{amount:"٣٫٥", category:"قهوة", wallet:"كاش"}` |
| `add_income` | `{amount:"850", category:"salary", wallet:"bank"}` |
| `add_transfer` | `{amount:"50", fromWallet:"bank", toWallet:"cash"}` |
| `contribute_to_goal` | `{goal:"Laptop", amount:"25"}` (`"-25"` withdraws) |
| `record_debt` | `{person:"Ahmad", direction:"lent", amount:"40", dueDate:"2026-12-25"}` |
| `pay_debt` | `{debt:"Ahmad", amount:"all"}` |
| `set_budget` | `{category:"coffee", amount:"20"}` (`"0"` removes the budget) |
| `undo_last_write` | Reverts the last change made through the MCP. Call it again to go further back. |

What these tools accept:

- **Amounts:** `"3.5"`, Arabic-Indic digits `"٣٫٥"`, `"1,250"`, a currency word (`"3.5 JOD"`, `"٣٫٥ دينار"`), or a calculator
  expression like `"2.5+1.25"`. Amounts are validated and rounded by Wafra (JOD: at most 3 decimals).
- **Categories:** an id (`cat_food`), a key (`food`), the English or Arabic name (`Coffee` / `قهوة`, with or without «ال»), a common word
  (`taxi`, `بنزين` → transport, `شاورما` → fast food, `كهرباء` → bills, `صيدلية` → health), or a close spelling.
- **Wallets:** a name (`Arab Bank`, `نقدي`) or a kind word (`cash`, `كاش`, `bank`, `بنك`, `cliq`) when only one wallet has that kind.
- **Members:** a name or `me` / `أنا`.
- **Dates:** `yyyy-MM-dd`, `today`, `yesterday` (`اليوم`, `أمس`). The default is today.

Each write tool returns the created record plus the totals it changed, such as the wallet balance, the category's spending against its
budget this month, safe-to-spend, goal progress or debt outstanding.

### Resources and prompts

- Resources: `wafra://overview` and `wafra://month/{yyyy-MM}` (JSON).
- Prompts (bilingual, with an optional `lang` argument):
  - `monthly_review(month?)`
  - `can_i_afford(item, price, byDate?)`
  - `savings_plan(target?, months?)`

### Example prompts

- «كم صرفت على الأكل هالشهر؟» → `month_summary` / `list_transactions {category:"food"}`
- «Can I afford a 600 JOD laptop by February?» → the `can_i_afford` prompt, or `get_overview` + `list_recurring` + `compare_months`
- «سجل قهوة ٣٫٥ دينار من الكاش» → `add_expense {amount:"٣٫٥", category:"قهوة", wallet:"كاش"}`
- «What were my unusual expenses last month?» → `spending_insights {from:"2026-11-01", to:"2026-11-30"}`
- «قارن مصاريفي هالشهر بالشهر الماضي» → `compare_months`
- «Ahmad paid me back 20 JOD in cash» → `pay_debt {debt:"Ahmad", amount:"20", wallet:"cash"}`
- «خلي ميزانية المطاعم ٤٠ دينار» → `set_budget {category:"food", amount:"40"}`

## 5. Safety

- **Read-only by default.** Without `--allow-write` the write tools don't exist. Each write tool also re-checks the flag.
- **Backups:** before the first write of each server session, the ledger is copied to `<ledger>.bak-<yyyyMMdd-HHmmss-fff>`. The newest 10
  backups are kept. To roll back, replace the ledger with a backup.
- **Atomic saves:** every write goes to a temp file in the same folder, which then replaces the ledger. A crash never leaves a half-written file.
- **One writer at a time:** writes hold an exclusive `<ledger>.lock` file. A second server or tool that tries to write waits, then fails
  with a readable "ledger is locked" message.
- **Journal (inside the ledger file):** each write gets an operation id. Its undo metadata, the post-write versions of the records
  it touched, and its original result are stored in an `mcpJournal` key of the backup envelope. The app's importer ignores that key.
  The journal is committed in the **same atomic replace** as the change itself, so a crash can never leave a write without its undo
  record. It keeps the last 500 operations, and the stored results of the last 50. If you replace the file with a fresh phone export,
  the journal starts empty, so there is nothing left to undo.
- **If the audit log can't be written** (disk full, file locked), the already committed write still succeeds. Only the exception type is
  printed to stderr, and the log is rebuilt from the journal at the next write or start.
- **Audit log:** `<ledger>.audit.log` is informational only. It is derived from the journal (re-derived at the next write or start if
  a crash interrupted it), with one JSON line per operation: timestamp, op id, tool, device, requestId and record ids. It holds no
  amounts and no notes.
- **Safe retries (send a `requestId`):** every write tool takes an optional `requestId`. **Clients should always send one**, for
  example a UUID per intended write.
  - Repeating a call with the same `requestId` returns the original result (`replayed: true`) instead of writing twice.
  - **Exact guarantee for keys:**
    1. The last **10,000** accepted keys, each at most **180 days** old, are kept as receipts. Reusing one replays: the stored
       result for the last 50 writes, otherwise `replayed: true` with the original op id and a "result no longer available" note.
       It never re-executes.
    2. Keys that age out of the receipts (over 180 days, or older than the last 10,000) are kept as hashes for the **50,000** most
       recently expired keys. Reusing one is refused with `[err_request_expired]`.
    3. A key older than both stores (more than 60,000 keyed writes back) is no longer tracked and would be accepted as a new write.
       No sound rule can do better: a requestId is opaque, so after its hash is evicted it can't be told apart from a key never seen
       before, and refusing all unknown keys would block every new write. Clients must not reuse requestIds; a UUID per intended
       write is enough.
  - Ledgers written by the previous Wafra.Mcp format keep their keys. Keyed entries are turned into receipts when the ledger is
    loaded (W39). A retry that can't be proven to have the same arguments is refused with the original op id, never re-executed.
  - Reusing a key for a different write is refused.
- **Best-effort dedupe without a `requestId`:** an identical request within 10 seconds is treated as a retry. "Identical" means the same
  tool, the same amount *value* (`"٣٫٥"` = `"3.5"` = `"2+1.5"`), the same resolved category, wallet and member, the same date, and the
  **exact** note (only trimmed and Unicode-normalized, so `"AB C"` ≠ `"ABC"`). A retry after 10 seconds without a `requestId` **can post
  twice**. Pass a new `requestId` to deliberately record a second identical entry.
- **Undo:** `undo_last_write` reverts the newest MCP write that hasn't been undone yet. It soft-deletes the created transaction,
  transfer, goal deposit, debt or repayment (a repayment undo also reopens the debt), or restores the previous budget. It **refuses,
  and changes nothing**, when the data changed after the MCP wrote it, compared by the full sync version Core's merge uses (UpdatedAt, DeviceId, and the record's content hash): the record was edited or deleted (for example in the app, then
  merged back), or a merge replaced its content under the same timestamp and device, a debt has any repayment, a budget is no longer the amount the MCP set, or a goal would go below 0. The error lists
  the conflicting records and the device that changed them. Undo never touches records created in the app.
  Records written by an earlier Wafra.Mcp version (before device tracking) are undone automatically only if they are provably
  untouched: same timestamp, this MCP's own device, and **every persisted field** equal to what the MCP wrote. That is
  rebuilt by replaying the original operation; only the creation stamp is checked against the operation's time window. Otherwise undo answers "this change
  predates device tracking; reverse it by hand".
  Each journaled hash carries the hash schema it was computed with; the hash is compared only when that schema is the current one.
  Records journaled with a device but no hash go through the same rebuild comparison (same timestamp, the recorded device, every
  persisted field equal). Records whose hash has no schema (internal builds before review 10, which used schema 1 or schema 2)
  must match the stored digest under either of those algorithms AND that rebuild comparison; an explicit schema 1 accepts only the
  frozen schema-1 algorithm. Any other schema is refused. Otherwise undo answers
  "predates the current content-hash tracking; reverse it by hand".
- **Validation:** every change goes through `WafraService`, with the same rules and error codes as the app, including free-plan limits.
  For example, a 4th open debt returns `[err_pro_required]`.
- A ledger written by a **newer** Wafra version is refused (`err_newer_version`) and never overwritten.

## 6. Limitations (Stage 1)

- It works on a file copy, not live on the phone. Syncing is a manual export, then MCP, then import.
- Pro is not carried in backups (by design), so the ledger file runs with the free-plan limits for debts, goals and wallets. Read tools
  are not limited.
- Only the tools listed above can change data. Editing or deleting arbitrary records, recurring rules, goals, loans and assets has to be
  done in the app.
- Due recurring items (salary, rent, and so on) are posted in memory when the file is read, just as the app does on open. They are saved
  to the file only with the next write. Their ids are deterministic, so they never duplicate on import.

---

## 7. Stage 2 roadmap (design only, not built)

**Goal:** a **remote MCP server over HTTP**, so ChatGPT connectors, Claude.ai custom connectors and mobile assistants can reach the
household's data without a PC, tied to the planned cloud household sync.

**Architecture**

- `Wafra.Mcp.Remote`: ASP.NET Core with `ModelContextProtocol.AspNetCore` (Streamable HTTP transport). It reuses the same tool classes:
  the tools depend on a ledger abstraction, so only `LedgerStore` is swapped for a sync-backed store.
- Storage is the household sync backend from SPEC v4 (Lambda + DynamoDB always-free tier, or the owner's server): per-record
  last-write-wins with the same `UpdatedAt`/`DeviceId`/content-hash rules, so MCP writes merge exactly like a phone's.
- Each MCP session acts as its own device (`mcp-remote-<client>`), so changes stay attributable and can be revoked.

**Security and consent**

- **Explicit opt-in per household:** off by default. The owner enables it in **More → Settings → AI assistants** and sees exactly which
  data categories are exposed.
- **OAuth 2.1** with PKCE and dynamic client registration, following the MCP authorization spec. The server is the protected resource
  and publishes its protected-resource metadata. The authorization server is our auth (or Cognito) with short-lived access tokens and
  refresh tokens.
- **Scopes:** `wafra.read` (read tools), `wafra.write` (write tools), and optionally `wafra.read:summary` (aggregates only, no notes or
  names). Read-only is the default grant, and write needs a second consent screen.
- **Revocation and visibility:** a "Connected assistants" list in the app with last use, scopes and a revoke button. Revoking also
  invalidates refresh tokens.
- **Audit:** a server-side audit trail per household, viewable in the app, with the same undo semantics as Stage 1.
- **Rate limits and data minimization:** row limits per call, no phone numbers, notes optional per scope, and no training use (documented).
- **Privacy notice:** shown at opt-in time. It explains that data returned to an assistant is processed by that assistant's provider.

**Rollout:** beta for Pro households → read-only connectors first → write scopes after the audit and undo UI ship.

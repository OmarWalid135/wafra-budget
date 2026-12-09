using System.Text.Json;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Wafra.Core;

namespace Wafra.Mcp;

/// <summary>
/// Write tools: registered only with --allow-write, and each one re-checks it (LedgerStore.Write). Every change goes through
/// WafraService (validation; DomainException codes become readable errors), and is committed together with its journal entry
/// (operation id, undo metadata, post-write versions, original result) in one atomic replace of the ledger file.
/// Retries are idempotent: same requestId → original result; identical write within 10 s → original result.
/// </summary>
[McpServerToolType]
public sealed class WriteTools(LedgerStore ledger)
{
    private const string AmountHelp = "Amount in the ledger currency (JOD: up to 3 decimals). Accepts \"3.5\", Arabic digits \"٣٫٥\", \"1,250\", " +
        "a trailing currency word (\"3.5 JOD\", \"٣٫٥ دينار\") or a simple expression \"2.5+1.25\".";
    private const string WalletHelp = "Wallet id, name or kind word (\"cash\"/\"كاش\"/\"نقدي\", \"bank\"/\"البنك\", \"cliq\"). Default: the first active wallet.";
    private const string DateHelp = "yyyy-MM-dd, \"today\" or \"yesterday\" (default today).";
    private const string RequestIdHelp = "RECOMMENDED: an idempotency key, unique per intended write (e.g. a UUID). Retrying with the same requestId " +
        "returns the original result instead of writing twice. Guarantee: the last 10,000 keys (max 180 days) are recognized and replayed; " +
        "the next 50,000 older keys are refused with err_request_expired; keys older than that are no longer tracked. Without it, only a best-effort " +
        "dedupe applies: an identical call (same amount, category, wallet, date and exact note) within 10 seconds is treated as a retry; a later " +
        "retry without a requestId CAN post twice. Use a new requestId to deliberately record a second identical entry.";
    private const string Confirm = " Confirm the amount, category and wallet with the user before calling when anything is ambiguous. " +
        "Safe to retry (see requestId). Undo with undo_last_write.";

    private static string Cur(WafraState s) => WafraService.Cur(s);
    private string Lang(WafraState s) => ledger.Lang(s);

    // ---------------------------------------------------------------- W37: typed request fingerprints

    /// <summary>SHA-256 of a canonical JSON object {tool, fields...} (field order fixed by the caller).</summary>
    internal static string Canon(string tool, params (string Key, string Value)[] fields)
    {
        var o = new System.Text.Json.Nodes.JsonObject { ["tool"] = tool };
        foreach (var (k, v) in fields) o[k] = v;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(o.ToJsonString())))[..32].ToLowerInvariant();
    }

    /// <summary>Free text kept exact: only trimmed and Unicode-NFC normalized ("AB C" ≠ "ABC").</summary>
    internal static string Exact(string? s) => (s ?? "").Trim().Normalize(NormalizationForm.FormC);

    /// <summary>Raw fingerprint: every argument exact (trim + NFC). Matches a retry even when names no longer resolve.</summary>
    internal static string Raw(string tool, string?[] args) =>
        Canon(tool, args.Select((a, i) => ("a" + i, Exact(a))).ToArray());

    private static string?[] Args(params string?[] a) => a;

    /// <summary>W39: the pre-review-3 fingerprint (lossy: digits unified, whitespace stripped, case/Arabic forms folded), only to
    /// check receipts backfilled from an old journal. Same argument order as the call sites.</summary>
    internal static string LegacyFingerprint(string tool, string?[] args)
    {
        var norm = string.Join("\u001f", args.Select(a => Resolve.Norm(Money.NormalizeDigits(a ?? ""))));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tool + "\u001e" + norm)))[..32].ToLowerInvariant();
    }

    private static string Dec(decimal d) => Money.Normalize(d).ToString(System.Globalization.CultureInfo.InvariantCulture);
    private string IsoDay(string? date) => (Resolve.Date(date, ledger.Today) ?? ledger.Today).ToIso();
    private static string WalletId(WafraState s, string? w) => string.IsNullOrWhiteSpace(w) ? "" : Resolve.Wallet(s, w).Id;

    private object CategoryTotals(WafraState s, string catId, DateOnly date)
    {
        var m = WafraService.MonthSummary(s, date);
        var line = m.ByCategory.FirstOrDefault(c => c.CatId == catId);
        return new
        {
            month = date.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
            categorySpentThisMonth = line?.Spent ?? 0, categoryBudget = line?.Budget ?? 0, categoryBudgetPct = line?.Pct,
            monthIncome = m.Income, monthExpense = m.Expense, monthNet = m.Net,
        };
    }

    // ================================================================ add_expense / add_income

    [McpServerTool(Name = "add_expense", Title = "Add an expense", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Record money spent. Example: \"سجل قهوة ٣٫٥ دينار من الكاش\" → {amount:'٣٫٥', category:'قهوة', wallet:'كاش'}. " +
        "Category: id (cat_coffee), key (coffee), English/Arabic name (Coffee / قهوة) or a common word (taxi→transport, بنزين→transport, شاورما→fastfood, " +
        "كهرباء→bills, صيدلية→health). Returns the created transaction, the wallet's new balance, the category's month spend vs. budget and safe-to-spend today." + Confirm)]
    public CallToolResult AddExpense(
        [Description(AmountHelp)] string amount,
        [Description("Expense category (AR/EN name, key or id). See list_categories.")] string category,
        [Description(WalletHelp)] string? wallet = null,
        [Description("Household member who spent it (name or id; default the current member).")] string? member = null,
        [Description(DateHelp)] string? date = null,
        [Description("Optional note (max 200 chars), e.g. the shop.")] string? note = null,
        [Description(RequestIdHelp)] string? requestId = null)
        => Output.Run(() => AddTx(TxType.Expense, "add_expense", amount, category, wallet, member, date, note, requestId));

    [McpServerTool(Name = "add_income", Title = "Add income", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Record money received (salary/الراتب, side income/دخل إضافي, gift/هدية or any income category). " +
        "Example: \"Got my 850 JOD salary in the bank\" → {amount:'850', category:'salary', wallet:'bank'}. Returns the transaction, wallet balance and month totals." + Confirm)]
    public CallToolResult AddIncome(
        [Description(AmountHelp)] string amount,
        [Description("Income category (salary, side, gift or their Arabic names). See list_categories type=income.")] string category,
        [Description(WalletHelp)] string? wallet = null,
        [Description("Household member (name or id; default current).")] string? member = null,
        [Description(DateHelp)] string? date = null,
        [Description("Optional note.")] string? note = null,
        [Description(RequestIdHelp)] string? requestId = null)
        => Output.Run(() => AddTx(TxType.Income, "add_income", amount, category, wallet, member, date, note, requestId));

    private ToolOutput AddTx(TxType type, string tool, string amount, string category, string? wallet, string? member, string? date, string? note, string? requestId) =>
        ledger.Write(tool, requestId,
            s => Canon(tool, ("amount", Dec(Resolve.Amount(s, amount))), ("category", Resolve.Category(s, category, type).Id),
                ("wallet", Resolve.EffectiveWallet(s, wallet)), ("member", Resolve.EffectiveMember(s, member)), ("date", IsoDay(date)), ("note", Exact(note))),
            Args(amount, category, wallet, member, date, note), (s, ctx) =>
        {
            var lang = Lang(s); var cur = Cur(s);
            var a = Resolve.Amount(s, amount);
            var cat = Resolve.Category(s, category, type);
            var walletId = Resolve.EffectiveWallet(s, wallet);   // W41: the same ids the fingerprint used
            var memberId = Resolve.EffectiveMember(s, member);
            var d = Resolve.Date(date, ledger.Today);
            var tx = ledger.Core.AddTx(s, new TxInput { Type = type, Amount = a, CatId = cat.Id, WalletId = walletId, MemberId = memberId, Date = d, Note = note, Source = TxSources.Mcp })!;
            ctx.Created("tx", tx.Id);
            var bal = WafraService.WalletBalance(s, tx.WalletId);
            var data = new
            {
                currency = cur,
                op = ctx.Op,
                created = Views.Tx(s, tx, lang),
                walletBalance = bal,
                totals = CategoryTotals(s, cat.Id, tx.Date),
                safeToSpendToday = WafraService.SafeToSpendToday(s, ledger.Today),
            };
            var catName = WafraService.CategoryName(s, cat.Id, lang);
            var wName = WafraService.FindAny(s.Wallets, tx.WalletId)?.Name;
            var summary = type == TxType.Expense
                ? Texts.L(lang, $"Recorded expense {Texts.Money(tx.Amount, cur)} for {catName} from {wName} on {tx.Date.ToIso()}. {wName} balance: {Texts.Money(bal, cur)}.",
                    $"تم تسجيل مصروف {Texts.Money(tx.Amount, cur)} على {catName} من {wName} بتاريخ {tx.Date.ToIso()}. رصيد {wName}: {Texts.Money(bal, cur)}.")
                : Texts.L(lang, $"Recorded income {Texts.Money(tx.Amount, cur)} ({catName}) into {wName} on {tx.Date.ToIso()}. {wName} balance: {Texts.Money(bal, cur)}.",
                    $"تم تسجيل دخل {Texts.Money(tx.Amount, cur)} ({catName}) في {wName} بتاريخ {tx.Date.ToIso()}. رصيد {wName}: {Texts.Money(bal, cur)}.");
            return new ToolOutput(summary, data);
        });

    // ================================================================ add_transfer

    [McpServerTool(Name = "add_transfer", Title = "Transfer between wallets", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Move money between two of the user's own wallets (e.g. ATM withdrawal bank → cash, top-up bank → CliQ). Not an expense or income. " +
        "Example: \"سحبت ٥٠ من البنك\" → {amount:'50', fromWallet:'bank', toWallet:'cash'}. Returns both new balances." + Confirm)]
    public CallToolResult AddTransfer(
        [Description(AmountHelp)] string amount,
        [Description("Source wallet (id, name or kind word).")] string fromWallet,
        [Description("Destination wallet (id, name or kind word).")] string toWallet,
        [Description(DateHelp)] string? date = null,
        [Description("Optional note.")] string? note = null,
        [Description("Household member (default current).")] string? member = null,
        [Description(RequestIdHelp)] string? requestId = null)
        => Output.Run(() => ledger.Write("add_transfer", requestId,
            s => Canon("add_transfer", ("amount", Dec(Resolve.Amount(s, amount))), ("from", WalletId(s, fromWallet)), ("to", WalletId(s, toWallet)),
                ("date", IsoDay(date)), ("note", Exact(note)), ("member", Resolve.EffectiveMember(s, member))),
            Args(amount, fromWallet, toWallet, date, note, member), (s, ctx) =>
        {
            var lang = Lang(s); var cur = Cur(s);
            var a = Resolve.Amount(s, amount);
            var fw = Resolve.Wallet(s, fromWallet); var tw = Resolve.Wallet(s, toWallet);
            var memberId = Resolve.EffectiveMember(s, member);
            var tx = ledger.Core.AddTransfer(s, new TransferInput
            {
                FromWalletId = fw.Id, ToWalletId = tw.Id, Amount = a, Date = Resolve.Date(date, ledger.Today), Note = note, MemberId = memberId,
            })!;
            ctx.Created("tx", tx.Id);
            var fb = WafraService.WalletBalance(s, fw.Id); var tb = WafraService.WalletBalance(s, tw.Id);
            var data = new { currency = cur, op = ctx.Op, created = Views.Tx(s, tx, lang), fromWalletBalance = fb, toWalletBalance = tb };
            return new ToolOutput(Texts.L(lang, $"Moved {Texts.Money(a, cur)} from {fw.Name} ({Texts.Money(fb, cur)}) to {tw.Name} ({Texts.Money(tb, cur)}).",
                $"تم تحويل {Texts.Money(a, cur)} من {fw.Name} ({Texts.Money(fb, cur)}) إلى {tw.Name} ({Texts.Money(tb, cur)})."), data);
        }));

    // ================================================================ contribute_to_goal

    [McpServerTool(Name = "contribute_to_goal", Title = "Save into a goal", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Deposit money into a savings goal (e.g. Laptop/لابتوب, Emergency fund/صندوق الطوارئ). A negative amount (\"-20\") withdraws from the goal " +
        "(cannot go below 0). If a wallet is given (or the goal has one), the money leaves/returns to that wallet. Returns the goal's new progress and monthly amount still needed." + Confirm)]
    public CallToolResult ContributeToGoal(
        [Description("Goal id or name (AR/EN). See list_goals.")] string goal,
        [Description(AmountHelp + " Prefix with '-' to withdraw.")] string amount,
        [Description("Wallet the money comes from (default: the goal's wallet, else none).")] string? wallet = null,
        [Description(DateHelp)] string? date = null,
        [Description("Optional note.")] string? note = null,
        [Description(RequestIdHelp)] string? requestId = null)
        => Output.Run(() => ledger.Write("contribute_to_goal", requestId,
            s => Canon("contribute_to_goal", ("goal", Resolve.Goal(s, goal).Id), ("amount", Dec(Resolve.Amount(s, amount, allowNegative: true))),
                ("wallet", string.IsNullOrWhiteSpace(wallet) ? Resolve.Goal(s, goal).WalletId ?? "" : WalletId(s, wallet)), ("date", IsoDay(date)), ("note", Exact(note))),
            Args(goal, amount, wallet, date, note), (s, ctx) =>
        {
            var lang = Lang(s); var cur = Cur(s);
            var g = Resolve.Goal(s, goal);
            var a = Resolve.Amount(s, amount, allowNegative: true);
            var w = string.IsNullOrWhiteSpace(wallet) ? null : Resolve.Wallet(s, wallet);
            var gt = ledger.Core.Contribute(s, g.Id, a, Resolve.Date(date, ledger.Today), w?.Id, note);
            ctx.Created("goalTx", gt.Id);
            var p = ledger.Core.GoalProgress(s, g.Id, ledger.Today);
            var data = new
            {
                currency = cur,
                op = ctx.Op,
                created = new { id = gt.Id, goalId = gt.GoalId, amount = gt.Amount, date = gt.Date, walletId = gt.WalletId, note = string.IsNullOrEmpty(gt.Note) ? null : gt.Note },
                goal = Views.Goal(s, ledger.Core, g, ledger.Today),
                walletBalance = gt.WalletId is null ? (decimal?)null : WafraService.WalletBalance(s, gt.WalletId),
            };
            var verb = a > 0 ? Texts.L(lang, "Saved", "تم ادخار") : Texts.L(lang, "Withdrew", "تم سحب");
            return new ToolOutput(Texts.L(lang, $"{verb} {Texts.Money(Math.Abs(a), cur)} {(a > 0 ? "into" : "from")} {g.Name}: {Texts.Money(p.Saved, cur)} of {Texts.Money(p.Target, cur)} ({p.Pct}%).",
                $"{verb} {Texts.Money(Math.Abs(a), cur)} {(a > 0 ? "في" : "من")} {g.Name}: {Texts.Money(p.Saved, cur)} من {Texts.Money(p.Target, cur)} ({p.Pct}%)."), data);
        }));

    // ================================================================ debts

    [McpServerTool(Name = "record_debt", Title = "Record a personal debt", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Record money lent to or borrowed from a person (friends/family, not bank loans). direction: \"lent\" = they owe me (سلّفت), " +
        "\"borrowed\" = I owe them (استلفت). If a wallet is given, the money leaves it (lent) or enters it (borrowed). " +
        "Example: \"I lent Ahmad 40 JOD cash, he'll pay back on the 25th\" → {person:'Ahmad', direction:'lent', amount:'40', wallet:'cash', dueDate:'2026-12-25'}." + Confirm)]
    public CallToolResult RecordDebt(
        [Description("Person's name.")] string person,
        [Description("lent (they owe me) | borrowed (I owe them).")] string direction,
        [Description(AmountHelp)] string amount,
        [Description("Date of the loan: " + DateHelp)] string? date = null,
        [Description("Optional due date yyyy-MM-dd.")] string? dueDate = null,
        [Description("Optional wallet the money left/entered (default: none, no wallet effect).")] string? wallet = null,
        [Description("Optional note.")] string? note = null,
        [Description(RequestIdHelp)] string? requestId = null)
        => Output.Run(() => ledger.Write("record_debt", requestId,
            s => Canon("record_debt", ("person", Exact(person)), ("direction", Resolve.Direction(direction).ToString()), ("amount", Dec(Resolve.Amount(s, amount))),
                ("date", IsoDay(date)), ("due", string.IsNullOrWhiteSpace(dueDate) ? "" : IsoDay(dueDate)), ("wallet", WalletId(s, wallet)), ("note", Exact(note))),
            Args(person, direction, amount, date, dueDate, wallet, note), (s, ctx) =>
        {
            var lang = Lang(s); var cur = Cur(s);
            var dir = Resolve.Direction(direction);
            var a = Resolve.Amount(s, amount);
            var w = string.IsNullOrWhiteSpace(wallet) ? null : Resolve.Wallet(s, wallet);
            var d = ledger.Core.AddDebt(s, new DebtInput
            {
                Person = person, Direction = dir, Amount = a, Date = Resolve.Date(date, ledger.Today), DueDate = Resolve.Date(dueDate, ledger.Today),
                WalletId = w?.Id, Note = note,
            });
            ctx.Created("debt", d.Id);
            var sum = ledger.Core.DebtsSummary(s, ledger.Today);
            var data = new { currency = cur, op = ctx.Op, created = Views.Debt(s, d, ledger.Today), owedToMe = sum.OwedToMe, iOwe = sum.IOwe,
                walletBalance = d.WalletId is null ? (decimal?)null : WafraService.WalletBalance(s, d.WalletId) };
            var text = dir == DebtDirection.Lent
                ? Texts.L(lang, $"Recorded: {d.Person} owes you {Texts.Money(a, cur)}. Total owed to you: {Texts.Money(sum.OwedToMe, cur)}.", $"تم التسجيل: {d.Person} عليه لك {Texts.Money(a, cur)}. مجموع ما لك: {Texts.Money(sum.OwedToMe, cur)}.")
                : Texts.L(lang, $"Recorded: you owe {d.Person} {Texts.Money(a, cur)}. Total you owe: {Texts.Money(sum.IOwe, cur)}.", $"تم التسجيل: عليك لـ{d.Person} {Texts.Money(a, cur)}. مجموع ما عليك: {Texts.Money(sum.IOwe, cur)}.");
            return new ToolOutput(text, data);
        }));

    [McpServerTool(Name = "pay_debt", Title = "Record a debt repayment", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Record a (partial) repayment of an open personal debt, in either direction (they paid me back, or I paid them). " +
        "The debt closes automatically when the outstanding amount reaches 0; paying more than outstanding fails (err_overpay). amount \"all\" pays the full outstanding." + Confirm)]
    public CallToolResult PayDebt(
        [Description("Debt id or the person's name (when they have one open debt). See list_debts.")] string debt,
        [Description(AmountHelp + " Or \"all\" / \"كامل\" for the full outstanding.")] string amount,
        [Description(DateHelp)] string? date = null,
        [Description("Wallet the payment went into/out of (default: the debt's wallet, else none).")] string? wallet = null,
        [Description(RequestIdHelp)] string? requestId = null)
        => Output.Run(() => ledger.Write("pay_debt", requestId,
            s => Canon("pay_debt", ("debt", DebtId(s, debt)),
                ("amount", IsAll(amount) ? "all" : Dec(Resolve.Amount(s, amount))), ("date", IsoDay(date)),
                ("wallet", string.IsNullOrWhiteSpace(wallet) ? DebtWallet(s, debt) : WalletId(s, wallet))),
            Args(debt, amount, date, wallet), (s, ctx) =>
        {
            var lang = Lang(s); var cur = Cur(s);
            var d = Resolve.Debt(s, debt);
            var a = IsAll(amount) ? WafraService.DebtOutstanding(s, d.Id) : Resolve.Amount(s, amount);
            var w = string.IsNullOrWhiteSpace(wallet) ? null : Resolve.Wallet(s, wallet);
            var p = ledger.Core.PayDebt(s, d.Id, a, Resolve.Date(date, ledger.Today), w?.Id);
            ctx.Created("debtPayment", p.Id);
            if (d.Closed) ctx.Touched("debt", d.Id);
            var left = WafraService.DebtOutstanding(s, d.Id);
            var data = new
            {
                currency = cur,
                op = ctx.Op,
                created = new { id = p.Id, debtId = p.DebtId, amount = p.Amount, date = p.Date, walletId = p.WalletId },
                debt = Views.Debt(s, d, ledger.Today),
                walletBalance = p.WalletId is null ? (decimal?)null : WafraService.WalletBalance(s, p.WalletId),
            };
            return new ToolOutput(Texts.L(lang, $"Recorded a {Texts.Money(a, cur)} repayment with {d.Person}; outstanding {Texts.Money(left, cur)}{(d.Closed ? " (closed)" : "")}.",
                $"تم تسجيل سداد {Texts.Money(a, cur)} مع {d.Person}؛ المتبقي {Texts.Money(left, cur)}{(d.Closed ? " (مُغلق)" : "")}."), data);
        }));

    // ================================================================ set_budget

    [McpServerTool(Name = "set_budget", Title = "Set a monthly category budget", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set the monthly budget of an EXPENSE category (\"0\" removes it). Example: \"خلي ميزانية القهوة ٢٠ دينار\" → {category:'قهوة', amount:'20'}. " +
        "Returns the category and this month's spend vs. the new budget. Undo restores the previous budget (refused if the budget was changed again since).")]
    public CallToolResult SetBudget(
        [Description("Expense category (AR/EN name, key or id).")] string category,
        [Description("Monthly budget amount; \"0\" = no budget. " + AmountHelp)] string amount,
        [Description(RequestIdHelp)] string? requestId = null)
        => Output.Run(() => ledger.Write("set_budget", requestId,
            s => Canon("set_budget", ("category", Resolve.Category(s, category, TxType.Expense).Id), ("amount", IsZero(amount) ? "0" : Dec(Resolve.Amount(s, amount)))),
            Args(category, amount), (s, ctx) =>
        {
            var lang = Lang(s); var cur = Cur(s);
            var cat = Resolve.Category(s, category, TxType.Expense);
            var a = IsZero(amount) ? 0m : Resolve.Amount(s, amount);
            var prev = cat.Budget;
            var c = ledger.Core.SetBudget(s, cat.Id, a);
            ctx.Created("categoryBudget", c.Id);
            ctx.Prev = prev; ctx.Set = c.Budget;
            var data = new { currency = cur, op = ctx.Op, category = Views.Category(c), previousBudget = prev, totals = CategoryTotals(s, c.Id, ledger.Today) };
            var name = WafraService.CategoryName(s, c.Id, lang);
            return new ToolOutput(Texts.L(lang, $"{name} budget set to {Texts.Money(c.Budget, cur)}/month.", $"تم ضبط ميزانية {name} على {Texts.Money(c.Budget, cur)} شهرياً."), data);
        }));

    // ================================================================ undo

    [McpServerTool(Name = "undo_last_write", Title = "Undo the last change made by this assistant", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Reverts the most recent write made through this MCP server that has not been undone yet (from the journal stored in the ledger file): " +
        "soft-deletes the created transaction/transfer/goal deposit/debt/repayment (a tombstone, so the deletion also syncs to the phone on import), " +
        "or restores the previous budget. It REFUSES (and changes nothing) when the record was edited, deleted or extended since, e.g. edited in the app, " +
        "a debt with repayments, or a budget changed again; the error lists the conflicting records. Call repeatedly to undo further back. " +
        "It never touches records created in the app.")]
    public CallToolResult UndoLastWrite([Description(RequestIdHelp)] string? requestId = null)
        => Output.Run(() => ledger.Write("undo_last_write", requestId,
            _ => Canon("undo_last_write", ("key", requestId ?? Guid.NewGuid().ToString("N"))), Args(requestId), (s, ctx) =>
        {
            var lang = Lang(s);
            var j = ctx.Journal;
            var last = j.Entries.LastOrDefault(e => e.Tool != "undo_last_write" && e.UndoneBy is null && e.Records.Count > 0)
                ?? throw new ToolError("Nothing to undo: no earlier write by this MCP server is left in this ledger's journal.");

            var conflicts = last.Records.SelectMany(r => Conflicts(s, j, last, r)).ToList();
            if (conflicts.Count > 0)
                throw new ToolError($"Cannot undo {last.Tool} (op {last.Op}, {last.Ts}): the data changed after the MCP wrote it. Nothing was changed. " +
                    "Conflicts: " + string.Join("; ", conflicts) + ". Fix it in the app instead.");

            var reverted = new List<object>();
            foreach (var r in last.Records) reverted.Add(Revert(s, r, last, ctx));
            ctx.UndoOf = last.Op;
            return new ToolOutput(Texts.L(lang, $"Undid {last.Tool} from {last.Ts}.", $"تم التراجع عن {last.Tool} ({last.Ts})."),
                new { op = ctx.Op, undone = new { op = last.Op, tool = last.Tool, ts = last.Ts }, reverted });
        }));

    /// <summary>W21: why a record can't be reverted (empty = safe): changed since the MCP's last write of it, gone, dependants, budget edited.</summary>
    private IEnumerable<string> Conflicts(WafraState s, McpJournal j, JournalEntry entry, JournalRecord r)
    {
        var e = LedgerStore.Entity(s, r.Kind, r.Id);
        if (e is null) { yield return $"{r.Kind} {r.Id} no longer exists in the ledger"; yield break; }
        if (e.Deleted) { yield return $"{r.Kind} {r.Id} was already deleted (device {Dev(e)})"; yield break; }
        if (r.Kind == "categoryBudget" && entry.Set is decimal set && ((Category)e).Budget != set)
            yield return $"category {r.Id} budget is now {Money.Format(((Category)e).Budget, WafraService.Cur(s))}, not the {Money.Format(set, WafraService.Cur(s))} the MCP set";
        // W21: full sync version (UpdatedAt, DeviceId), for budgets too (changed away and back is still a later user decision).
        var known = LedgerStore.LastKnownVersion(j, r.Kind, r.Id) ?? r;
        if (string.IsNullOrEmpty(known.Device))
        {
            // recorded before device tracking: provably untouched only via the rebuild comparison
            foreach (var c in LegacyConflicts(s, entry, r, e, known, ledger.DeviceId, Predates)) yield return c;
        }
        else if (e.UpdatedAt.UtcTicks != known.Version || !string.Equals(e.DeviceId ?? "", known.Device, StringComparison.Ordinal))
            yield return $"{r.Kind} {r.Id} was edited after the MCP wrote it (last change {IsoDate.Stamp(e.UpdatedAt)} by device {Dev(e)})";
        else if (known.Hash is null)
        {
            // W52: recorded before content hashes: same id/ticks/device can still carry other content, so prove it untouched by
            // the rebuild comparison
            foreach (var c in LegacyConflicts(s, entry, r, e, known, known.Device, PredatesHash)) yield return c;
        }
        else if (known.HashSchema is null or LegacyContentHashV1.Schema)
        {
            // W57/W58: digest from an internal build. The rebuild alone tolerates 'created' within the op's window, so the record
            // must ALSO still have exactly the stored digest under an algorithm that build could have used. Untagged digests were
            // written by two builds: f7a8885 (frozen schema 1) and 477a8cf (schema 2 = Core's current ContentHash, before the
            // tag existed), so either matches. An explicit schema 1 accepts only schema 1.
            var stored = LedgerStore.RoundTrip(e);
            var matches = string.Equals(LegacyContentHashV1.Hash(stored), known.Hash, StringComparison.Ordinal)
                || (known.HashSchema is null && LedgerStore.CurrentHashSchema == 2
                    && string.Equals(WafraService.ContentHash(stored), known.Hash, StringComparison.Ordinal));
            if (!matches)
                yield return $"{r.Kind} {r.Id} {PredatesHash} (its content no longer matches the digest the MCP recorded)";
            else
                foreach (var c in LegacyConflicts(s, entry, r, e, known, known.Device, PredatesHash)) yield return c;
        }
        else if (known.HashSchema != LedgerStore.CurrentHashSchema)
            // unknown schema: the digest can't be verified, and the rebuild alone isn't proof (W57), so never guess
            yield return $"{r.Kind} {r.Id} was journaled with content-hash schema {known.HashSchema}, which this Wafra.Mcp can't verify; reverse it by hand in the app";
        else if (!string.Equals(WafraService.ContentHash(e), known.Hash, StringComparison.Ordinal))
            yield return $"{r.Kind} {r.Id} has different content than the MCP wrote under the same timestamp and device (replaced by a merge); reverse it by hand in the app";
        if (r.Kind == "debt")
            foreach (var p in WafraService.Live(s.DebtPayments).Where(p => p.DebtId == r.Id))
                yield return $"debtPayment {p.Id} ({p.Date.ToIso()}, device {Dev(p)}) belongs to this debt";
        if (r.Kind == "goalTx")
        {
            var gt = (GoalTx)e; var cur = WafraService.Cur(s);
            if (Money.ToMinor(WafraService.GoalSaved(s, gt.GoalId), cur) - Money.ToMinor(gt.Amount, cur) < 0)
                yield return $"goal {gt.GoalId} would go below 0 (money was withdrawn after this deposit)";
        }
    }

    /// <summary>Open debt first (what pay_debt uses), else any live debt (a retry after the first call closed it).</summary>
    private static string DebtId(WafraState s, string debt)
    {
        try { return Resolve.Debt(s, debt).Id; }
        catch (ToolError) { return Resolve.Debt(s, debt, includeClosed: true).Id; }
    }

    private static string DebtWallet(WafraState s, string debt) =>
        WafraService.FindAny(s.Debts, DebtId(s, debt))?.WalletId ?? "";

    private static bool IsAll(string? amount) => Resolve.Norm(amount) is "all" or "full" or "كامل" or "كل" or "الكل";
    private static bool IsZero(string? amount) => Money.NormalizeDigits(amount ?? "").Trim() is "0" or "0.0" or "0.00" or "0.000";

    // ---------------------------------------------------------------- W21 (review 5): versions recorded before device tracking

    private const string Predates = "predates device tracking (written by an earlier Wafra.Mcp version); reverse it by hand in the app";
    private const string PredatesHash = "predates the current content-hash tracking (written by an earlier Wafra.Mcp version) and can't be proven unchanged; reverse it by hand in the app";

    /// <summary>
    /// A version recorded without a device (pre-review-3 journal) can't rule out an equal-timestamp edit by another device, so automatic
    /// undo is allowed only when the record is provably untouched: same UpdatedAt ticks, DeviceId = this MCP's own device, AND every
    /// stored field equal to what the MCP wrote (taken from the op's original result, kept in the journal). Anything else, including a
    /// result no longer stored, refuses.
    /// </summary>
    private IEnumerable<string> LegacyConflicts(WafraState s, JournalEntry entry, JournalRecord r, SyncEntity e, JournalRecord known,
        string expectedDevice, string Predates)
    {
        if (e.UpdatedAt.UtcTicks != known.Version || !string.Equals(e.DeviceId ?? "", expectedDevice, StringComparison.Ordinal))
        {
            yield return $"{r.Kind} {r.Id} {Predates} (it was changed since: last change {IsoDate.Stamp(e.UpdatedAt)} by device {Dev(e)})";
            yield break;
        }
        var written = entry.Result is JsonElement res && res.TryGetProperty("data", out var data)
            && data.TryGetProperty(r.Kind == "categoryBudget" ? "category" : "created", out var w) && w.ValueKind == JsonValueKind.Object ? w : (JsonElement?)null;
        if (written is null)
        {
            yield return $"{r.Kind} {r.Id} {Predates} (the values the MCP wrote are no longer stored, so it can't be proven unchanged)";
            yield break;
        }
        var expected = ExpectedEntity(s, r, entry, written.Value);
        if (expected is null)
        {
            yield return $"{r.Kind} {r.Id} {Predates} (what the MCP wrote can't be reconstructed any more, so it can't be proven unchanged)";
            yield break;
        }
        var diff = PersistedDiff(e, expected, entry.Ts);
        if (diff.Count > 0)
            yield return $"{r.Kind} {r.Id} {Predates} (differs from what the MCP wrote: {string.Join(", ", diff)})";
    }

    /// <summary>Persisted keys never compared: identity and sync metadata (checked separately).</summary>
    internal static readonly string[] SyncKeys = { "id", "updatedAt", "deviceId", "deleted" };

    /// <summary>
    /// W21 (review 6): EVERY persisted field of the live entity vs. what the op wrote, generically: both are serialized with the
    /// ledger's own JSON contract (WafraJson) and all keys are compared by value, so fields added to the entity later are covered
    /// automatically. Only <see cref="SyncKeys"/> are skipped. "created" is the op's own clock stamp, which can't be replayed
    /// exactly: it must lie within [op time − 1 s, op time + 5 s].
    /// </summary>
    internal static List<string> PersistedDiff(SyncEntity current, SyncEntity expected, string opTs)
    {
        var a = JsonSerializer.SerializeToElement(current, current.GetType(), WafraJson.Options);
        var b = JsonSerializer.SerializeToElement(expected, expected.GetType(), WafraJson.Options);
        var keys = a.EnumerateObject().Select(p => p.Name).Union(b.EnumerateObject().Select(p => p.Name)).Except(SyncKeys).OrderBy(k => k, StringComparer.Ordinal);
        var diff = new List<string>();
        foreach (var k in keys)
        {
            if (k == "created")
            {
                var ok = a.TryGetProperty(k, out var c) && c.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(c.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var created)
                    && DateTimeOffset.TryParse(opTs, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var op)
                    && created >= op.AddSeconds(-1) && created <= op.AddSeconds(5);
                if (!ok && b.TryGetProperty(k, out _)) diff.Add(k);
                continue;
            }
            if (Sem(a, k) != Sem(b, k)) diff.Add(k);
        }
        return diff;
    }

    /// <summary>Canonical value: null / missing / "" are equal (the JSON contract omits nulls), decimals exact, objects key-sorted.</summary>
    private static string Sem(JsonElement o, string key) =>
        o.TryGetProperty(key, out var v) ? Canonical(v) : "~";

    private static string Canonical(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => "~",
        JsonValueKind.String => v.GetString() is { Length: > 0 } str ? "s:" + str : "~",
        JsonValueKind.Number => "n:" + (v.TryGetDecimal(out var d) ? Money.Normalize(d).ToString(System.Globalization.CultureInfo.InvariantCulture) : v.GetRawText()),
        JsonValueKind.Object => "{" + string.Join(",", v.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => p.Name + "=" + Canonical(p.Value))) + "}",
        JsonValueKind.Array => "[" + string.Join(",", v.EnumerateArray().Select(Canonical)) + "]",
        _ => v.GetRawText(),
    };

    /// <summary>
    /// What a pre-device-tracking op wrote, rebuilt by REPLAYING it through WafraService on a scratch copy of the ledger with the
    /// values from its stored result (that version of the MCP passed no Source/CaptureId/Occurrence/phone, so Core's defaults
    /// apply exactly as they did then). Categories: the current category with the stored name/icon/type/kind/archived and the budget
    /// the MCP set. null when the op can't be replayed any more (then undo refuses).
    /// </summary>
    private SyncEntity? ExpectedEntity(WafraState s, JournalRecord r, JournalEntry entry, JsonElement w)
    {
        string? S(string k) => w.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        decimal D(string k) => w.TryGetProperty(k, out var v) && v.TryGetDecimal(out var d) ? d : throw new ToolError(k);
        DateOnly? Dt(string k) => IsoDate.TryParse(S(k), out var d) ? d : null;
        T E<T>(string k) => w.GetProperty(k).Deserialize<T>(WafraJson.Options)!;
        try
        {
            var clone = WafraJson.Clone(s);
            clone.Settings.DeviceId = ledger.DeviceId;
            var core = new WafraService(ledger.Core.Clock);
            switch (r.Kind)
            {
                case "tx":
                {
                    clone.Tx.RemoveAll(x => x.Id == r.Id);
                    var type = E<TxType>("type");
                    return type == TxType.Transfer
                        ? core.AddTransfer(clone, new TransferInput { Id = r.Id, FromWalletId = S("walletId") ?? "", ToWalletId = S("toWalletId") ?? "", Amount = D("amount"), Date = Dt("date"), Note = S("note"), MemberId = S("memberId") })
                        : core.AddTx(clone, new TxInput { Id = r.Id, Type = type, Amount = D("amount"), CatId = S("categoryId"), WalletId = S("walletId"), MemberId = S("memberId"), Date = Dt("date"), Note = S("note"), Source = S("source") });
                }
                case "goalTx":
                {
                    clone.GoalTx.RemoveAll(x => x.Id == r.Id);
                    var g = core.Contribute(clone, S("goalId") ?? "", D("amount"), Dt("date"), S("walletId"), S("note"));
                    g.Id = r.Id;
                    return g;
                }
                case "debt":
                {
                    clone.Debts.RemoveAll(x => x.Id == r.Id);
                    var d = core.AddDebt(clone, new DebtInput { Person = S("person") ?? "", Direction = E<DebtDirection>("direction"), Amount = D("amount"), Date = Dt("date"), DueDate = Dt("dueDate"), WalletId = S("walletId"), Note = S("note") });
                    d.Id = r.Id;
                    return d;
                }
                case "debtPayment":
                {
                    clone.DebtPayments.RemoveAll(x => x.Id == r.Id);
                    var debt = WafraService.FindAny(clone.Debts, S("debtId"));
                    if (debt is not null) debt.Closed = false; // as it was before this payment
                    var p = core.PayDebt(clone, S("debtId") ?? "", D("amount"), Dt("date"), S("walletId"));
                    p.Id = r.Id;
                    return p;
                }
                case "categoryBudget":
                {
                    var c = WafraService.FindAny(clone.Categories, r.Id)!;
                    c.Type = E<TxType>("type");
                    c.Name = new LocalizedText(S("nameEn"), S("nameAr"));
                    c.Icon = S("icon");
                    c.Kind = E<CategoryKind>("kind");
                    c.Archived = w.TryGetProperty("archived", out var ar) && ar.ValueKind == JsonValueKind.True;
                    c.Budget = entry.Set ?? D("monthlyBudget");
                    return c;
                }
                default: return null;
            }
        }
        catch (Exception ex) when (ex is DomainException or ToolError or JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    private static string Dev(SyncEntity e) => string.IsNullOrEmpty(e.DeviceId) ? "unknown" : e.DeviceId;

    private object Revert(WafraState s, JournalRecord r, JournalEntry entry, WriteContext ctx)
    {
        switch (r.Kind)
        {
            case "tx":
                ledger.Core.DeleteTx(s, r.Id);
                ctx.Touched("tx", r.Id);
                return new { kind = r.Kind, id = r.Id, deleted = true };
            case "debt":
                ledger.Core.DeleteDebt(s, r.Id); // no live repayments (checked), so nothing else is cascaded
                ctx.Touched("debt", r.Id);
                return new { kind = r.Kind, id = r.Id, deleted = true };
            case "goalTx":
                SoftDelete(s, WafraService.Find(s.GoalTx, r.Id)!);
                ctx.Touched("goalTx", r.Id);
                return new { kind = r.Kind, id = r.Id, deleted = true };
            case "debtPayment":
            {
                var p = WafraService.Find(s.DebtPayments, r.Id)!;
                SoftDelete(s, p);
                ctx.Touched("debtPayment", r.Id);
                var d = WafraService.FindAny(s.Debts, p.DebtId);
                var reopened = false;
                if (d is { Deleted: false, Closed: true } && WafraService.DebtOutstanding(s, d.Id) > 0)
                {
                    d.Closed = false; Stamp(s, d); reopened = true;
                    ctx.Touched("debt", d.Id);
                }
                return new { kind = r.Kind, id = r.Id, deleted = true, debtReopened = reopened };
            }
            case "categoryBudget":
            {
                var c = ledger.Core.SetBudget(s, r.Id, entry.Prev ?? 0m);
                ctx.Touched("categoryBudget", r.Id);
                return new { kind = r.Kind, id = r.Id, restoredBudget = c.Budget };
            }
            default:
                throw new ToolError($"Cannot undo records of kind \"{r.Kind}\".");
        }
    }

    // WafraService has no public delete for goal deposits / debt payments; mirror its SoftDelete + Touch (tombstone, LWW stamp, device).
    private void SoftDelete(WafraState s, SyncEntity e) { e.Deleted = true; Stamp(s, e); }
    private void Stamp(WafraState s, SyncEntity e)
    {
        var now = ledger.Core.Clock.Now.ToUniversalTime();
        e.UpdatedAt = now > e.UpdatedAt ? now : e.UpdatedAt.AddTicks(1);
        e.DeviceId = s.Settings.DeviceId;
    }
}

using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Wafra.Core;

namespace Wafra.Mcp;

/// <summary>Read-only tools (always registered). Each call loads a fresh snapshot of the ledger file.</summary>
[McpServerToolType]
public sealed class ReadTools(LedgerStore ledger)
{
    internal const string Units = " Amounts are in the ledger currency (field `currency`, e.g. JOD with 3 decimals: 1.250 = 1 dinar 250 fils). Dates are yyyy-MM-dd.";

    private (WafraState S, string Cur, string Lang, DateOnly Today) Ctx()
    {
        var s = ledger.Load();
        return (s, WafraService.Cur(s), ledger.Lang(s), ledger.Today);
    }

    // ================================================================ overview

    [McpServerTool(Name = "get_overview", Title = "Wafra overview", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("START HERE. Today's snapshot of the household's money: the Today briefing (bills due, overdue debts, budget alerts, goals behind, " +
        "paused recurring items), safe-to-spend today, net worth (wallets + assets + goal savings + money owed to me − money I owe − remaining loans), " +
        "this month's income/expense/net/budget left, and wallet balances." + Units)]
    public CallToolResult GetOverview() => Output.Run(Overview);

    internal ToolOutput Overview()
    {
        var (s, cur, lang, today) = Ctx();
        var brief = ledger.Core.TodayBriefing(s, today, lang);
        var nw = WafraService.NetWorth(s);
        var safe = WafraService.SafeToSpendToday(s, today);
        var m = WafraService.MonthSummary(s, today);
        var data = new
        {
            today,
            currency = cur,
            decimals = Money.Decimals(cur),
            lang,
            readOnly = !ledger.AllowWrite,
            briefing = brief.Select(b => new { kind = b.KindKey, severity = b.SeverityKey, text = Texts.Briefing(b, lang), @params = b.Params }).ToList(),
            safeToSpendToday = safe,
            netWorth = nw,
            month = new
            {
                month = today.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                income = m.Income, expense = m.Expense, net = m.Net,
                totalBudget = m.TotalBudget, budgetLeft = m.TotalBudget > 0 ? m.BudgetLeft : (decimal?)null,
                daysLeft = IsoDate.DaysBetween(today, m.To) + 1,
            },
            wallets = WafraService.ActiveWallets(s).Select(w => new { id = w.Id, name = w.Name, kind = w.Kind, balance = WafraService.WalletBalance(s, w.Id) }).ToList(),
            members = WafraService.Live(s.Settings.Members).Select(x => new { id = x.Id, name = x.Name, current = x.Id == s.Settings.CurrentMemberId }).ToList(),
            counts = new
            {
                transactions = WafraService.Live(s.Tx).Count(),
                openDebts = WafraService.OpenDebts(s).Count(),
                activeGoals = WafraService.ActiveGoals(s).Count(),
                activeRecurring = WafraService.ActiveRecurring(s).Count(),
            },
        };
        var summary = Texts.L(lang,
            $"{today.ToIso()}: net worth {Texts.Money(nw.Total, cur)}, safe to spend today {Texts.Money(safe, cur)}, this month spent {Texts.Money(m.Expense, cur)} of income {Texts.Money(m.Income, cur)}; {brief.Count} briefing item(s).",
            $"{today.ToIso()}: صافي الثروة {Texts.Money(nw.Total, cur)}، الآمن للصرف اليوم {Texts.Money(safe, cur)}، مصروف الشهر {Texts.Money(m.Expense, cur)} من دخل {Texts.Money(m.Income, cur)}؛ {brief.Count} تنبيه.");
        return new(summary, data);
    }

    // ================================================================ transactions

    [McpServerTool(Name = "list_transactions", Title = "List transactions", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Search the ledger's transactions (newest first) with optional filters, and get totals of the matches by type. " +
        "Examples: all coffee this month → {from:'2026-12-01', category:'coffee'}; Sara's spending → {member:'Sara', type:'expense'}; " +
        "search notes → {text:'shawarma'}. Category accepts an id (cat_food), key (food), English or Arabic name (Food / طعام) or a common word (taxi, بنزين)." + Units)]
    public CallToolResult ListTransactions(
        [Description("Start date inclusive, yyyy-MM-dd. Default: no lower bound.")] string? from = null,
        [Description("End date inclusive, yyyy-MM-dd. Default: no upper bound.")] string? to = null,
        [Description("Category id/key/name (AR or EN).")] string? category = null,
        [Description("Wallet id, name or kind word (cash/كاش, bank/بنك).")] string? wallet = null,
        [Description("Household member id or name (\"me\" = current member).")] string? member = null,
        [Description("expense | income | transfer.")] string? type = null,
        [Description("Free text matched against note, category, wallet and member names (AR/EN, case-insensitive).")] string? text = null,
        [Description("Max rows returned, 1–500 (default 50). Totals always cover all matches.")] int? limit = null)
        => Output.Run(() => Transactions(from, to, category, wallet, member, type, text, limit));

    internal ToolOutput Transactions(string? from, string? to, string? category, string? wallet, string? member, string? type, string? text, int? limit)
    {
        var (s, cur, lang, today) = Ctx();
        var f = Resolve.Date(from, today); var t = Resolve.Date(to, today);
        TxType? tt = string.IsNullOrWhiteSpace(type) ? null : Resolve.Norm(type) switch
        {
            "expense" or "expenses" or "مصروف" or "مصاريف" => TxType.Expense,
            "income" or "دخل" => TxType.Income,
            "transfer" or "transfers" or "تحويل" => TxType.Transfer,
            _ => throw new ToolError("type must be expense, income or transfer."),
        };
        var cat = string.IsNullOrWhiteSpace(category) ? null : Resolve.Category(s, category, tt is TxType.Transfer ? null : tt);
        var w = string.IsNullOrWhiteSpace(wallet) ? null : Resolve.Wallet(s, wallet);
        var mem = string.IsNullOrWhiteSpace(member) ? null : Resolve.Member(s, member);
        var q = Resolve.Norm(text);
        var n = Math.Clamp(limit ?? 50, 1, 500);
        var rows = WafraService.Live(s.Tx).Where(x =>
            (f is null || x.Date >= f) && (t is null || x.Date <= t) && (tt is null || x.Type == tt) &&
            (cat is null || x.CatId == cat.Id) &&
            (w is null || x.WalletId == w.Id || x.ToWalletId == w.Id) &&
            (mem is null || (string.IsNullOrEmpty(x.MemberId) ? s.Settings.CurrentMemberId : x.MemberId) == mem.Id) &&
            (q.Length == 0 || Haystack(s, x).Contains(q, StringComparison.Ordinal)))
            .OrderByDescending(x => x.Date).ThenByDescending(x => x.Created, StringComparer.Ordinal).ToList();
        decimal Sum(TxType k) => Money.Sum(rows.Where(x => x.Type == k).Select(x => x.Amount), cur);
        var data = new
        {
            currency = cur,
            filters = new { from = f, to = t, category = cat?.Id, wallet = w?.Id, member = mem?.Id, type = tt, text },
            matched = rows.Count,
            returned = Math.Min(n, rows.Count),
            totals = new { expense = Sum(TxType.Expense), income = Sum(TxType.Income), transfer = Sum(TxType.Transfer) },
            transactions = rows.Take(n).Select(x => Views.Tx(s, x, lang)).ToList(),
        };
        var summary = Texts.L(lang,
            $"{rows.Count} matching transaction(s) (showing {data.returned}); expenses {Texts.Money(data.totals.expense, cur)}, income {Texts.Money(data.totals.income, cur)}.",
            $"{rows.Count} عملية مطابقة (المعروض {data.returned})؛ المصاريف {Texts.Money(data.totals.expense, cur)}، الدخل {Texts.Money(data.totals.income, cur)}.");
        return new(summary, data);
    }

    private static string Haystack(WafraState s, Tx x)
    {
        var c = WafraService.FindAny(s.Categories, x.CatId);
        return Resolve.Norm(string.Join(" | ", x.Note, c?.Name?.En, c?.Name?.Ar, WafraService.FindAny(s.Wallets, x.WalletId)?.Name,
            WafraService.FindAny(s.Wallets, x.ToWalletId)?.Name, Views.MemberName(s, x.MemberId)));
    }

    // ================================================================ month summary / compare

    [McpServerTool(Name = "month_summary", Title = "Month summary", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Income, expense, net and savings rate for one calendar month; spending by category (with budget, % used and left), " +
        "daily-life vs. fixed monthly spending (category kind daily/monthly), spending by household member, and total budget left. " +
        "Transfers between wallets are excluded. Example: \"كم صرفت على الأكل هالشهر؟\" → month_summary {} then read byCategory." + Units)]
    public CallToolResult MonthSummary([Description("Month as yyyy-MM (default: current month). Also accepts \"last\".")] string? month = null)
        => Output.Run(() => MonthCore(month));

    internal ToolOutput MonthCore(string? month)
    {
        var (s, cur, lang, today) = Ctx();
        var m0 = Resolve.Month(month, today);
        var m = WafraService.MonthSummary(s, m0);
        var current = m0.Year == today.Year && m0.Month == today.Month;
        var view = Views.Month(s, m, lang);
        var data = new
        {
            currency = cur,
            summary = view,
            transactionCount = WafraService.Live(s.Tx).Count(x => x.Date >= m.From && x.Date <= m.To && x.Type != TxType.Transfer),
            isCurrentMonth = current,
            daysElapsed = current ? today.Day : (int?)null,
            safeToSpendToday = current ? WafraService.SafeToSpendToday(s, today) : (decimal?)null,
        };
        var top = m.ByCategory.FirstOrDefault(c => c.Spent > 0);
        var summary = Texts.L(lang,
            $"{m0:yyyy-MM}: income {Texts.Money(m.Income, cur)}, expense {Texts.Money(m.Expense, cur)}, net {Texts.Money(m.Net, cur)}" + (top is null ? "." : $"; top category {WafraService.CategoryName(s, top.CatId, lang)} {Texts.Money(top.Spent, cur)}."),
            $"{m0:yyyy-MM}: الدخل {Texts.Money(m.Income, cur)}، المصروف {Texts.Money(m.Expense, cur)}، الصافي {Texts.Money(m.Net, cur)}" + (top is null ? "." : $"؛ أعلى فئة {WafraService.CategoryName(s, top.CatId, lang)} {Texts.Money(top.Spent, cur)}."));
        return new(summary, data);
    }

    [McpServerTool(Name = "compare_months", Title = "Compare two months", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Compare two months: income/expense/net and per-category spending with the change (amount and %), largest changes first. " +
        "Default: last month (a) vs. this month (b). When b is the current (partial) month, also returns a fair same-day comparison " +
        "(a's spending up to the same day of month)." + Units)]
    public CallToolResult CompareMonths(
        [Description("Baseline month yyyy-MM (default: previous month).")] string? monthA = null,
        [Description("Month to compare, yyyy-MM (default: current month).")] string? monthB = null)
        => Output.Run(() => CompareCore(monthA, monthB));

    internal ToolOutput CompareCore(string? monthA, string? monthB)
    {
        var (s, cur, lang, today) = Ctx();
        var b0 = Resolve.Month(monthB, today);
        var a0 = string.IsNullOrWhiteSpace(monthA) ? b0.AddMonths(-1) : Resolve.Month(monthA, today);
        var a = WafraService.MonthSummary(s, a0); var b = WafraService.MonthSummary(s, b0);
        decimal? Pct(decimal x, decimal y) => x == 0 ? null : Math.Round((y - x) / x * 100, 1);
        var ids = a.ByCategory.Select(c => c.CatId).Union(b.ByCategory.Select(c => c.CatId)).ToList();
        var cats = ids.Select(id =>
        {
            var x = a.ByCategory.FirstOrDefault(c => c.CatId == id)?.Spent ?? 0;
            var y = b.ByCategory.FirstOrDefault(c => c.CatId == id)?.Spent ?? 0;
            return new { categoryId = id, category = WafraService.CategoryName(s, id, lang), a = x, b = y, change = y - x, changePct = Pct(x, y) };
        }).Where(c => c.a != 0 || c.b != 0).OrderByDescending(c => Math.Abs(c.change)).ToList();
        var partial = b0.Year == today.Year && b0.Month == today.Month;
        object? sameDay = null;
        if (partial)
        {
            var day = Math.Min(today.Day, DateTime.DaysInMonth(a0.Year, a0.Month));
            var cut = new DateOnly(a0.Year, a0.Month, day);
            var aToDate = Money.Sum(WafraService.Live(s.Tx).Where(x => x.Type == TxType.Expense && x.Date >= a.From && x.Date <= cut).Select(x => x.Amount), cur);
            sameDay = new { throughDay = today.Day, aExpenseToDate = aToDate, bExpenseToDate = b.Expense, change = b.Expense - aToDate, changePct = Pct(aToDate, b.Expense) };
        }
        var data = new
        {
            currency = cur,
            a = new { month = a0.ToString("yyyy-MM", CultureInfo.InvariantCulture), income = a.Income, expense = a.Expense, net = a.Net },
            b = new { month = b0.ToString("yyyy-MM", CultureInfo.InvariantCulture), income = b.Income, expense = b.Expense, net = b.Net, partial },
            change = new { income = b.Income - a.Income, expense = b.Expense - a.Expense, net = b.Net - a.Net, expensePct = Pct(a.Expense, b.Expense) },
            sameDayComparison = sameDay,
            byCategory = cats,
        };
        var summary = Texts.L(lang,
            $"{a0:yyyy-MM} → {b0:yyyy-MM}: expense {Texts.Money(a.Expense, cur)} → {Texts.Money(b.Expense, cur)}" + (partial ? " (current month is partial)." : "."),
            $"{a0:yyyy-MM} ← {b0:yyyy-MM}: المصروف {Texts.Money(a.Expense, cur)} ← {Texts.Money(b.Expense, cur)}" + (partial ? " (الشهر الحالي لم ينته)." : "."));
        return new(summary, data);
    }

    // ================================================================ wallets / budgets / categories

    [McpServerTool(Name = "list_wallets", Title = "Wallets and balances", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("All wallets (cash, bank, e-wallet such as CliQ, card) with current balances (opening balance + income − expenses ± transfers − goal deposits ± debts), " +
        "plus household members. Use the wallet names/ids with add_expense, add_income and add_transfer." + Units)]
    public CallToolResult ListWallets([Description("Include archived wallets (default false).")] bool includeArchived = false)
        => Output.Run(() =>
        {
            var (s, cur, lang, _) = Ctx();
            var ws = WafraService.Live(s.Wallets).Where(w => includeArchived || !w.Archived).ToList();
            var total = Money.Sum(ws.Where(w => !w.Archived).Select(w => WafraService.WalletBalance(s, w.Id)), cur);
            var data = new
            {
                currency = cur,
                total,
                wallets = ws.Select(w => Views.Wallet(s, w)).ToList(),
                members = WafraService.Live(s.Settings.Members).Select(x => new { id = x.Id, name = x.Name, current = x.Id == s.Settings.CurrentMemberId }).ToList(),
            };
            return new ToolOutput(Texts.L(lang, $"{ws.Count} wallet(s), total {Texts.Money(total, cur)}.", $"{ws.Count} محفظة، المجموع {Texts.Money(total, cur)}."), data);
        });

    [McpServerTool(Name = "list_budgets", Title = "Budgets", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Monthly category budgets for a month: budget, spent, left, % used, status (ok | near ≥80% | over >100%) and pace versus the share of the month elapsed. " +
        "Use set_budget (write mode) to change a budget." + Units)]
    public CallToolResult ListBudgets([Description("Month yyyy-MM (default current).")] string? month = null)
        => Output.Run(() =>
        {
            var (s, cur, lang, today) = Ctx();
            var m0 = Resolve.Month(month, today);
            var m = WafraService.MonthSummary(s, m0);
            var days = DateTime.DaysInMonth(m0.Year, m0.Month);
            var current = m0.Year == today.Year && m0.Month == today.Month;
            var elapsedPct = current ? Math.Round(today.Day * 100m / days, 1) : (m0 < new DateOnly(today.Year, today.Month, 1) ? 100m : 0m);
            var lines = m.ByCategory.Where(c => c.Budget > 0).Select(c => new
            {
                categoryId = c.CatId,
                category = WafraService.CategoryName(s, c.CatId, lang),
                kind = WafraService.GetCategory(s, c.CatId)?.Kind ?? CategoryKind.Daily,
                budget = c.Budget,
                spent = c.Spent,
                left = c.Budget - c.Spent,
                pct = c.Pct,
                status = c.Pct > 100 ? "over" : c.Pct >= 80 ? "near" : "ok",
                pace = c.Pct > elapsedPct + 10 ? "ahead_of_month" : "on_pace",
            }).ToList();
            var data = new { currency = cur, month = m0.ToString("yyyy-MM", CultureInfo.InvariantCulture), monthElapsedPct = elapsedPct, totalBudget = m.TotalBudget, totalSpent = m.Expense, budgetLeft = m.BudgetLeft, budgets = lines };
            var over = lines.Count(l => l.status == "over");
            return new ToolOutput(Texts.L(lang, $"{lines.Count} budget(s), {over} over; total budget left {Texts.Money(m.BudgetLeft, cur)}.", $"{lines.Count} ميزانية، {over} متجاوزة؛ المتبقي {Texts.Money(m.BudgetLeft, cur)}."), data);
        });

    [McpServerTool(Name = "list_categories", Title = "Categories", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("All categories with id, key, English and Arabic names, type (expense/income), kind (daily = day-to-day, monthly = fixed bills) and monthly budget. " +
        "Default expense categories: food/طعام, fastfood/وجبات سريعة, coffee/قهوة, groceries/البقالة, transport/مواصلات, bills/فواتير, rent/إيجار, " +
        "loan/قسط القرض, subs/اشتراكات, shopping/تسوّق, health/صحة, family/العائلة, entertainment/ترفيه, other/أخرى. Income: salary/الراتب, side/دخل إضافي, gift/هدية.")]
    public CallToolResult ListCategories([Description("expense | income (default both).")] string? type = null)
        => Output.Run(() =>
        {
            var (s, _, lang, _) = Ctx();
            var t = Resolve.Norm(type);
            var cats = WafraService.Live(s.Categories).Where(c => t.Length == 0 || (t == "income") == (c.Type == TxType.Income)).ToList();
            return new ToolOutput(Texts.L(lang, $"{cats.Count} categories.", $"{cats.Count} فئة."), new { categories = cats.Select(Views.Category).ToList() });
        });

    // ================================================================ goals / debts / loans / assets / recurring

    [McpServerTool(Name = "list_goals", Title = "Savings goals", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Savings goals with target, saved, remaining, % done, deadline, months left, monthly amount needed to finish on time, " +
        "status (done | on_track | behind | no_deadline), expected-by-now and auto-saving amount." + Units)]
    public CallToolResult ListGoals([Description("Include archived goals (default false).")] bool includeArchived = false)
        => Output.Run(() =>
        {
            var (s, cur, lang, today) = Ctx();
            var goals = WafraService.Live(s.Goals).Where(g => includeArchived || !g.Archived).ToList();
            var views = goals.Select(g => Views.Goal(s, ledger.Core, g, today)).ToList();
            var saved = Money.Sum(goals.Select(g => WafraService.GoalSaved(s, g.Id)), cur);
            return new ToolOutput(Texts.L(lang, $"{goals.Count} goal(s), {Texts.Money(saved, cur)} saved in total.", $"{goals.Count} هدف، المدّخر {Texts.Money(saved, cur)}."),
                new { currency = cur, totalSaved = saved, goals = views });
        });

    [McpServerTool(Name = "list_debts", Title = "Debts (owed to me / I owe)", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Personal debts with friends/family: direction lent = they owe me (owedToMe), borrowed = I owe them (iOwe); original amount, paid, outstanding, " +
        "due date and days overdue. Totals owedToMe / iOwe and the overdue list. Phone numbers are never returned." + Units)]
    public CallToolResult ListDebts([Description("Include closed (fully paid) debts (default false).")] bool includeClosed = false)
        => Output.Run(() =>
        {
            var (s, cur, lang, today) = Ctx();
            var sum = ledger.Core.DebtsSummary(s, today);
            var debts = WafraService.Live(s.Debts).Where(d => includeClosed || !d.Closed).OrderBy(d => d.DueDate ?? DateOnly.MaxValue).ToList();
            var data = new { currency = cur, owedToMe = sum.OwedToMe, iOwe = sum.IOwe, overdue = sum.Overdue, debts = debts.Select(d => Views.Debt(s, d, today)).ToList() };
            return new ToolOutput(Texts.L(lang, $"Owed to you {Texts.Money(sum.OwedToMe, cur)}, you owe {Texts.Money(sum.IOwe, cur)}; {sum.Overdue.Count} overdue.",
                $"لك {Texts.Money(sum.OwedToMe, cur)}، عليك {Texts.Money(sum.IOwe, cur)}؛ {sum.Overdue.Count} متأخر."), data);
        });

    [McpServerTool(Name = "list_loans", Title = "Installment loans", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Installment loans (bank/car/personal): monthly payment, total months, installments posted, installments left, remaining amount, next payment date and wallet." + Units)]
    public CallToolResult ListLoans() => Output.Run(() =>
    {
        var (s, cur, lang, _) = Ctx();
        var loans = WafraService.Live(s.Loans).Select(l =>
        {
            var r = WafraService.FindAny(s.Recurring, l.RecurringId);
            var posted = WafraService.Live(s.Tx).Count(t => t.RecurringId == l.RecurringId);
            return new
            {
                id = l.Id, name = l.Name, lender = string.IsNullOrEmpty(l.Lender) ? null : l.Lender, monthlyPayment = l.MonthlyPayment,
                totalMonths = l.TotalMonths, startDate = l.StartDate, installmentsPosted = posted,
                installmentsLeft = r is { Deleted: false } ? r.RemainingCount : null,
                remaining = WafraService.LoanRemaining(s, l.Id),
                nextDate = r is { Deleted: false, Active: true } ? r.NextDate : (DateOnly?)null,
                active = r is { Deleted: false, Active: true }, pausedReason = r?.PausedReason,
                wallet = l.WalletId is null ? null : WafraService.FindAny(s.Wallets, l.WalletId)?.Name,
            };
        }).ToList();
        var total = Money.Sum(loans.Select(l => l.remaining), cur);
        return new ToolOutput(Texts.L(lang, $"{loans.Count} loan(s), {Texts.Money(total, cur)} remaining.", $"{loans.Count} قرض، المتبقي {Texts.Money(total, cur)}."),
            new { currency = cur, totalRemaining = total, loans });
    });

    [McpServerTool(Name = "list_assets", Title = "Assets (gold, property, vehicles)", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Assets: gold (grams × karat 24/21/18 × the ledger's per-gram gold price), property, vehicles and other, with current value, purchase value and gain. " +
        "Also returns the gold prices used and how many days old they are (update them in the app)." + Units)]
    public CallToolResult ListAssets() => Output.Run(() =>
    {
        var (s, cur, lang, today) = Ctx();
        var gp = s.Settings.GoldPrices ?? new GoldPrices();
        var assets = WafraService.Live(s.Assets).Select(a =>
        {
            var v = WafraService.AssetValue(s, a);
            return new
            {
                id = a.Id, kind = a.Kind, name = a.Name, grams = a.Grams, karat = a.Karat,
                pricePerGram = a.Kind == AssetKind.Gold ? gp[a.Karat ?? 0] : (decimal?)null,
                value = v, purchaseValue = a.PurchaseValue, gain = a.PurchaseValue is decimal p ? v - p : (decimal?)null,
                date = a.Date, note = string.IsNullOrEmpty(a.Note) ? null : a.Note,
            };
        }).ToList();
        var total = Money.Sum(assets.Select(a => a.value), cur);
        var upd = s.Settings.GoldPricesUpdated;
        return new ToolOutput(Texts.L(lang, $"{assets.Count} asset(s) worth {Texts.Money(total, cur)}.", $"{assets.Count} أصل بقيمة {Texts.Money(total, cur)}."), new
        {
            currency = cur, total,
            goldPrices = new { k24 = gp.K24, k21 = gp.K21, k18 = gp.K18, updated = upd, daysOld = upd is DateOnly u ? IsoDate.DaysBetween(u, today) : (int?)null },
            assets,
        });
    });

    [McpServerTool(Name = "list_recurring", Title = "Recurring bills, income and savings", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Recurring items (salary, rent, bills, subscriptions, loan installments, automatic goal savings): amount, category, monthly/weekly schedule, " +
        "next date, remaining count, and whether it is paused (pausedReason, e.g. its wallet was deleted). Sorted by next date. " +
        "Also returns the expected fixed monthly outflow/inflow." + Units)]
    public CallToolResult ListRecurring([Description("Include paused/finished rules (default true).")] bool includeInactive = true)
        => Output.Run(() =>
        {
            var (s, cur, lang, _) = Ctx();
            var rules = WafraService.Live(s.Recurring).Where(r => includeInactive || r.Active).OrderBy(r => !r.Active).ThenBy(r => r.NextDate).ToList();
            decimal Monthly(Func<Recurring, bool> f) => Money.Sum(WafraService.ActiveRecurring(s).Where(f)
                .Select(r => r.Variable ? r.Amount : r.Freq == RecurrenceFreq.Weekly ? Money.Round(r.Amount * 52m / 12m, cur)
                    : r.Freq == RecurrenceFreq.Biweekly ? Money.Round(r.Amount * 26m / 12m, cur) : r.Amount), cur);
            var outM = Monthly(r => r.Kind == RecurringKind.Tx && r.Type == TxType.Expense);
            var inM = Monthly(r => r.Kind == RecurringKind.Tx && r.Type == TxType.Income);
            var saveM = Monthly(r => r.Kind == RecurringKind.Goal);
            var paused = rules.Count(r => !r.Active && !string.IsNullOrEmpty(r.PausedReason));
            return new ToolOutput(Texts.L(lang, $"{rules.Count} recurring item(s), {paused} paused; fixed monthly out {Texts.Money(outM, cur)}, in {Texts.Money(inM, cur)}.",
                    $"{rules.Count} عملية متكررة، {paused} متوقفة؛ الثابت الشهري خارج {Texts.Money(outM, cur)}، داخل {Texts.Money(inM, cur)}."),
                new { currency = cur, monthlyFixedExpense = outM, monthlyFixedIncome = inM, monthlyAutoSavings = saveM, recurring = rules.Select(r => Views.Recurring(s, r, lang)).ToList() });
        });

    // ================================================================ insights / export

    [McpServerTool(Name = "spending_insights", Title = "Spending insights", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Analysis of expenses in a date range (default: this month to date): top categories with share %, the biggest single expenses, " +
        "daily average, a naive month-end projection, recurring vs. variable share, daily-kind vs. fixed-kind share, spending by weekday, and anomalies " +
        "(an expense more than 3× the median of its category over the previous 180 days, needs ≥3 earlier samples)." + Units)]
    public CallToolResult SpendingInsights(
        [Description("Start yyyy-MM-dd (default: 1st of current month).")] string? from = null,
        [Description("End yyyy-MM-dd (default: today).")] string? to = null)
        => Output.Run(() => InsightsCore(from, to));

    internal ToolOutput InsightsCore(string? from, string? to)
    {
        var (s, cur, lang, today) = Ctx();
        var f = Resolve.Date(from, today) ?? new DateOnly(today.Year, today.Month, 1);
        var t = Resolve.Date(to, today) ?? today;
        if (t < f) throw new ToolError("to must be on or after from.");
        var all = WafraService.Live(s.Tx).Where(x => x.Type == TxType.Expense).ToList();
        var exp = all.Where(x => x.Date >= f && x.Date <= t).ToList();
        var total = Money.Sum(exp.Select(x => x.Amount), cur);
        var days = IsoDate.DaysBetween(f, t < today ? t : (today < f ? f : today)) + 1;
        var dailyAvg = Money.Round(total / Math.Max(1, days), cur);
        decimal Share(decimal x) => total == 0 ? 0 : Math.Round(x / total * 100, 1);
        var top = exp.GroupBy(x => x.CatId ?? "").Select(g => (id: g.Key, sum: Money.Sum(g.Select(x => x.Amount), cur), n: g.Count()))
            .OrderByDescending(g => g.sum).Take(8)
            .Select(g => new { categoryId = g.id, category = WafraService.CategoryName(s, g.id, lang), spent = g.sum, sharePct = Share(g.sum), count = g.n }).ToList();
        var biggest = exp.OrderByDescending(x => x.Amount).Take(5).Select(x => Views.Tx(s, x, lang)).ToList();
        var anomalies = new List<object>();
        foreach (var x in exp)
        {
            var hist = all.Where(y => y.CatId == x.CatId && y.Id != x.Id && y.Date < x.Date && y.Date >= x.Date.AddDays(-180)).Select(y => y.Amount).OrderBy(v => v).ToList();
            if (hist.Count < 3) continue;
            var med = hist.Count % 2 == 1 ? hist[hist.Count / 2] : (hist[hist.Count / 2 - 1] + hist[hist.Count / 2]) / 2;
            if (med > 0 && x.Amount > 3 * med)
                anomalies.Add(new { transaction = Views.Tx(s, x, lang), categoryMedian = Money.Round(med, cur), timesMedian = Math.Round(x.Amount / med, 1) });
        }
        var recurring = Money.Sum(exp.Where(x => !string.IsNullOrEmpty(x.RecurringId)).Select(x => x.Amount), cur);
        var fixedKind = Money.Sum(exp.Where(x => WafraService.FindAny(s.Categories, x.CatId)?.Kind == CategoryKind.Monthly).Select(x => x.Amount), cur);
        var monthStartToNow = f.Day == 1 && f.Year == today.Year && f.Month == today.Month && t >= today;
        decimal? projected = null;
        if (monthStartToNow)
        {
            var dim = DateTime.DaysInMonth(f.Year, f.Month);
            var variable = Money.Sum(exp.Where(x => string.IsNullOrEmpty(x.RecurringId)).Select(x => x.Amount), cur);
            var upcoming = Money.Sum(WafraService.ActiveRecurring(s).Where(r => r.Kind == RecurringKind.Tx && r.Type == TxType.Expense && r.NextDate > today && r.NextDate <= new DateOnly(f.Year, f.Month, dim)).Select(r => r.Amount), cur);
            projected = Money.Round(recurring + upcoming + variable / today.Day * dim, cur);
        }
        var weekdays = exp.GroupBy(x => x.Date.DayOfWeek).OrderBy(g => g.Key)
            .Select(g => new { weekday = g.Key.ToString(), spent = Money.Sum(g.Select(x => x.Amount), cur), count = g.Count() }).ToList();
        var data = new
        {
            currency = cur, from = f, to = t, days, totalExpense = total, count = exp.Count, dailyAverage = dailyAvg,
            projectedMonthTotal = projected,
            projectionMethod = projected is null ? null : "recurring posted + recurring still due this month + variable spending × days in month / days elapsed",
            recurringSharePct = Share(recurring), variableSharePct = total == 0 ? 0 : 100 - Share(recurring),
            fixedKindSharePct = Share(fixedKind), dailyKindSharePct = total == 0 ? 0 : 100 - Share(fixedKind),
            topCategories = top, biggestExpenses = biggest, anomalies, byWeekday = weekdays,
        };
        var summary = Texts.L(lang,
            $"{f.ToIso()}..{t.ToIso()}: spent {Texts.Money(total, cur)} ({exp.Count} expenses), {Texts.Money(dailyAvg, cur)}/day; {anomalies.Count} unusual expense(s)." + (top.Count > 0 ? $" Top: {top[0].category} {top[0].sharePct}%." : ""),
            $"{f.ToIso()}..{t.ToIso()}: صرفت {Texts.Money(total, cur)} ({exp.Count} مصروف)، {Texts.Money(dailyAvg, cur)} يومياً؛ {anomalies.Count} مصروف غير معتاد." + (top.Count > 0 ? $" الأعلى: {top[0].category} {top[0].sharePct}%." : ""));
        return new(summary, data);
    }

    [McpServerTool(Name = "export_csv", Title = "Export transactions as CSV", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Returns CSV text (date,type,category,amount,note; sorted by date; transfers as \"From → To\") for a date range, the same format as the app's CSV export. " +
        "Both bounds optional and inclusive." + Units)]
    public CallToolResult ExportCsv(
        [Description("Start yyyy-MM-dd (optional).")] string? from = null,
        [Description("End yyyy-MM-dd (optional).")] string? to = null)
        => Output.Run(() =>
        {
            var (s, cur, lang, today) = Ctx();
            var f = Resolve.Date(from, today); var t = Resolve.Date(to, today);
            var csv = WafraService.ToCsv(s, f, t);
            var rows = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length - 1;
            return new ToolOutput(Texts.L(lang, $"CSV with {rows} row(s).", $"ملف CSV فيه {rows} سطر."), new { currency = cur, from = f, to = t, rows, csv });
        });
}

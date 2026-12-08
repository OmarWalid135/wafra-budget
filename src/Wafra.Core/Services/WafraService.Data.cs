using System.Text;
using System.Text.Json;

namespace Wafra.Core;

public sealed partial class WafraService
{
    // ================================================================ backup / household merge
    private static readonly string[] CollectionKeys =
        { "categories", "wallets", "tx", "recurring", "goals", "goalTx", "debts", "debtPayments", "loans", "assets" };

    /// <summary>
    /// Backup envelope {app:'wafra', version:2, exported, state} as indented JSON (same format as JS exportJSON).
    /// includeDeleted = true keeps tombstones (needed for household sync); pass false for a file meant for the JS prototype.
    /// </summary>
    public string ExportJson(WafraState state, bool includeDeleted = true)
    {
        var s = state;
        if (!includeDeleted)
        {
            s = WafraJson.Clone(state);
            s.Settings.Members.RemoveAll(x => x.Deleted);
            s.Categories.RemoveAll(x => x.Deleted); s.Wallets.RemoveAll(x => x.Deleted); s.Tx.RemoveAll(x => x.Deleted);
            s.Recurring.RemoveAll(x => x.Deleted); s.Goals.RemoveAll(x => x.Deleted); s.GoalTx.RemoveAll(x => x.Deleted);
            s.Debts.RemoveAll(x => x.Deleted); s.DebtPayments.RemoveAll(x => x.Deleted); s.Loans.RemoveAll(x => x.Deleted);
            s.Assets.RemoveAll(x => x.Deleted);
        }
        return WafraJson.SerializeBackup(new WafraBackup { App = "wafra", Version = StateVersion, Exported = NowStamp(), State = s });
    }

    private sealed class Payload
    {
        public required WafraState Src;
        public required List<Member> Members;
        public required string ProCode;
        public required string SrcCur;
        public required bool HasGoldPrices;
        public required GoldPrices GoldPrices;
        public required DateOnly? GoldPricesUpdated;
    }

    private static bool Str(string? s) => s is not null;

    private static bool ValidCategory(Category x) => x.Type is TxType.Expense or TxType.Income && x.Name is not null
        && x.Budget >= 0 && x.Kind is CategoryKind.Daily or CategoryKind.Monthly;
    private static bool ValidWallet(Wallet x) => Str(x.Name) && Enum.IsDefined(x.Kind);
    private static bool ValidTx(Tx x)
    {
        if (!(x.Amount > 0 && x.Amount <= Money.MaxAmount && x.Date != default && !string.IsNullOrEmpty(x.WalletId))) return false;
        return x.Type == TxType.Transfer ? Str(x.ToWalletId) : x.Type is TxType.Expense or TxType.Income && Str(x.CatId);
    }
    private static bool ValidRecurring(Recurring x)
    {
        if (!(x.Amount > 0 && Enum.IsDefined(x.Freq) && x.NextDate != default && x.RemainingCount is null or >= 0
              && !string.IsNullOrEmpty(x.WalletId))) return false;
        if (x.Freq == RecurrenceFreq.Monthly ? x.Day is < 1 or > 31 : x.Day is < 0 or > 6) return false;
        return x.Kind == RecurringKind.Goal ? Str(x.GoalId) : x.Kind == RecurringKind.Tx && x.Type is TxType.Expense or TxType.Income && Str(x.CatId);
    }
    private static bool ValidGoal(Goal x) => Str(x.Name) && x.Target > 0;
    private static bool ValidGoalTx(GoalTx x) => !string.IsNullOrEmpty(x.GoalId) && x.Date != default;
    private static bool ValidDebt(Debt x) => Str(x.Person) && Enum.IsDefined(x.Direction) && x.Amount > 0 && x.Date != default;
    private static bool ValidDebtPayment(DebtPayment x) => !string.IsNullOrEmpty(x.DebtId) && x.Amount > 0 && x.Date != default;
    private static bool ValidLoan(Loan x) => Str(x.Name) && x.MonthlyPayment > 0 && x.TotalMonths >= 1 && x.StartDate != default
        && !string.IsNullOrEmpty(x.RecurringId);
    private static bool ValidAsset(Asset x) => Enum.IsDefined(x.Kind) && Str(x.Name)
        && (x.Kind == AssetKind.Gold ? x.Grams is > 0 && x.Karat is 24 or 21 or 18 : x.Value is >= 0);

    private static void CheckAll<T>(List<T> list, string key, Func<T, bool> valid, Dictionary<string, HashSet<string>> seen) where T : SyncEntity
    {
        var ids = seen[key] = new HashSet<string>();
        for (var i = 0; i < list.Count; i++)
        {
            var x = list[i];
            if (x is null || string.IsNullOrEmpty(x.Id) || !valid(x)) throw Fail(ErrorCodes.Backup, $"{key}[{i}]");
            ids.Add(x.Id);
        }
    }

    /// <summary>Parses + fully validates; returns the migrated incoming state or throws err_backup/err_currency. Never touches state.</summary>
    private static Payload ReadPayload(WafraState state, string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse((json ?? "").TrimStart('﻿')); }
        catch (JsonException) { throw Fail(ErrorCodes.Backup, "json"); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("app", out var app) || app.ValueKind != JsonValueKind.String || app.GetString() != "wafra"
                || !root.TryGetProperty("version", out var ver) || ver.ValueKind != JsonValueKind.Number
                || !ver.TryGetDouble(out var v) || v < 1 || v > StateVersion
                || !root.TryGetProperty("state", out var st) || st.ValueKind != JsonValueKind.Object)
                throw Fail(ErrorCodes.Backup, "envelope");
            var hasGold = false;
            if (st.TryGetProperty("settings", out var se) && se.ValueKind != JsonValueKind.Null)
            {
                if (se.ValueKind != JsonValueKind.Object) throw Fail(ErrorCodes.Backup, "settings");
                if (se.TryGetProperty("members", out var mem) && mem.ValueKind is not (JsonValueKind.Null or JsonValueKind.Array))
                    throw Fail(ErrorCodes.Backup, "members");
                if (se.TryGetProperty("currency", out var cu) && cu.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
                    throw Fail(ErrorCodes.Backup, "currency");
                hasGold = se.TryGetProperty("goldPrices", out var gp) && gp.ValueKind == JsonValueKind.Object;
            }
            foreach (var k in CollectionKeys)
                if (st.TryGetProperty(k, out var arr) && arr.ValueKind is not (JsonValueKind.Null or JsonValueKind.Array))
                    throw Fail(ErrorCodes.Backup, k);

            WafraState src;
            try { src = WafraJson.DeserializeState(st) ?? throw Fail(ErrorCodes.Backup, "state"); }
            catch (JsonException e) { throw Fail(ErrorCodes.Backup, e.Path ?? "state"); }
            catch (InvalidOperationException) { throw Fail(ErrorCodes.Backup, "state"); }
            catch (FormatException) { throw Fail(ErrorCodes.Backup, "state"); }

            var raw = src.Settings;
            var members = raw?.Members ?? new List<Member>();
            for (var i = 0; i < members.Count; i++)
                if (members[i] is null || string.IsNullOrEmpty(members[i].Id) || members[i].Name is null) throw Fail(ErrorCodes.Backup, $"members[{i}]");
            var p = new Payload
            {
                Src = src, Members = members.ToList(), ProCode = raw?.ProCode ?? "",
                SrcCur = (string.IsNullOrEmpty(raw?.Currency) ? "JOD" : raw!.Currency).ToUpperInvariant(),
                HasGoldPrices = hasGold, GoldPrices = raw?.GoldPrices?.Clone() ?? new GoldPrices(), GoldPricesUpdated = raw?.GoldPricesUpdated,
            };
            var hadMembers = members.Count > 0;
            foreach (var (k, list) in new (string, System.Collections.IList?)[] { ("categories", src.Categories), ("wallets", src.Wallets),
                ("tx", src.Tx), ("recurring", src.Recurring), ("goals", src.Goals), ("goalTx", src.GoalTx), ("debts", src.Debts),
                ("debtPayments", src.DebtPayments), ("loans", src.Loans), ("assets", src.Assets) })
                if (list is not null) for (var i = 0; i < list.Count; i++) if (list[i] is null) throw Fail(ErrorCodes.Backup, $"{k}[{i}]");

            MigrateInto(src, false);
            if (!hadMembers) src.Settings.Members = new();

            var seen = new Dictionary<string, HashSet<string>>();
            CheckAll(src.Categories, "categories", ValidCategory, seen);
            CheckAll(src.Wallets, "wallets", ValidWallet, seen);
            CheckAll(src.Tx, "tx", ValidTx, seen);
            CheckAll(src.Recurring, "recurring", ValidRecurring, seen);
            CheckAll(src.Goals, "goals", ValidGoal, seen);
            CheckAll(src.GoalTx, "goalTx", ValidGoalTx, seen);
            CheckAll(src.Debts, "debts", ValidDebt, seen);
            CheckAll(src.DebtPayments, "debtPayments", ValidDebtPayment, seen);
            CheckAll(src.Loans, "loans", ValidLoan, seen);
            CheckAll(src.Assets, "assets", ValidAsset, seen);

            bool HasWallet(string? id) => id is not null && (seen["wallets"].Contains(id) || FindAny(state.Wallets, id) is not null);
            bool HasCat(string? id) => id is not null && (seen["categories"].Contains(id) || FindAny(state.Categories, id) is not null);
            bool HasGoal(string? id) => id is not null && (seen["goals"].Contains(id) || FindAny(state.Goals, id) is not null);
            bool HasDebt(string? id) => id is not null && (seen["debts"].Contains(id) || FindAny(state.Debts, id) is not null);
            for (var i = 0; i < src.Tx.Count; i++)
            {
                var t = src.Tx[i];
                if (!HasWallet(t.WalletId) || (t.Type == TxType.Transfer ? !HasWallet(t.ToWalletId) : !HasCat(t.CatId))) throw Fail(ErrorCodes.Backup, $"tx[{i}]");
            }
            for (var i = 0; i < src.Recurring.Count; i++)
            {
                var r = src.Recurring[i];
                if (r.Kind == RecurringKind.Goal ? !HasGoal(r.GoalId) : !HasCat(r.CatId)) throw Fail(ErrorCodes.Backup, $"recurring[{i}]");
            }
            for (var i = 0; i < src.GoalTx.Count; i++) if (!HasGoal(src.GoalTx[i].GoalId)) throw Fail(ErrorCodes.Backup, $"goalTx[{i}]");
            for (var i = 0; i < src.DebtPayments.Count; i++) if (!HasDebt(src.DebtPayments[i].DebtId)) throw Fail(ErrorCodes.Backup, $"debtPayments[{i}]");
            if (p.SrcCur != Cur(state).ToUpperInvariant() && Live(state.Tx).Any() && src.Tx.Count > 0) throw Fail(ErrorCodes.Currency);
            return p;
        }
    }

    /// <summary>LWW order: UpdatedAt, then DeviceId (ordinal). &gt; 0 when a is newer.</summary>
    public static int CompareVersion(SyncEntity a, SyncEntity b)
    {
        var c = a.UpdatedAt.CompareTo(b.UpdatedAt);
        return c != 0 ? c : string.CompareOrdinal(a.DeviceId ?? "", b.DeviceId ?? "");
    }

    private static void MergeList<T>(List<T> local, List<T> incoming, bool household, ref int added, ref int updated) where T : SyncEntity
    {
        foreach (var item in incoming)
        {
            var i = local.FindIndex(x => x.Id == item.Id);
            if (i < 0) { local.Add(item); added++; continue; }
            var mine = local[i];
            var cmp = CompareVersion(item, mine);
            if (household ? cmp <= 0 : cmp < 0) continue;
            if (item is Recurring ri && mine is Recurring rm && ri.NextDate < rm.NextDate)
            {
                // never rewind a schedule: restore keeps the further copy (JS); household keeps the newer edit but the further progress
                if (!household) continue;
                ri.NextDate = rm.NextDate; ri.RemainingCount = rm.RemainingCount;
                if (rm.RemainingCount is <= 0) ri.Active = false;
            }
            local[i] = item; updated++;
        }
    }

    private ImportResult MergeInto(WafraState state, Payload p, bool household)
    {
        int added = 0, updated = 0;
        var src = p.Src;
        MergeList(state.Categories, src.Categories, household, ref added, ref updated);
        MergeList(state.Wallets, src.Wallets, household, ref added, ref updated);
        MergeList(state.Tx, src.Tx, household, ref added, ref updated);
        MergeList(state.Recurring, src.Recurring, household, ref added, ref updated);
        MergeList(state.Goals, src.Goals, household, ref added, ref updated);
        MergeList(state.GoalTx, src.GoalTx, household, ref added, ref updated);
        MergeList(state.Debts, src.Debts, household, ref added, ref updated);
        MergeList(state.DebtPayments, src.DebtPayments, household, ref added, ref updated);
        MergeList(state.Loans, src.Loans, household, ref added, ref updated);
        MergeList(state.Assets, src.Assets, household, ref added, ref updated);
        var ls = state.Settings;
        foreach (var m in p.Members)
        {
            var mine = FindAny(ls.Members, m.Id);
            if (mine is null) { ls.Members.Add(new Member { Id = m.Id, Name = m.Name, UpdatedAt = m.UpdatedAt, DeviceId = m.DeviceId, Deleted = m.Deleted }); continue; }
            var cmp = CompareVersion(m, mine);
            if (household ? cmp <= 0 : cmp < 0) continue;
            mine.Name = m.Name; mine.UpdatedAt = m.UpdatedAt; mine.DeviceId = m.DeviceId; mine.Deleted = m.Deleted;
        }
        if (Find(ls.Members, ls.CurrentMemberId) is null && Live(ls.Members).FirstOrDefault() is Member first) ls.CurrentMemberId = first.Id;
        if (p.HasGoldPrices && p.GoldPricesUpdated is DateOnly gu && (ls.GoldPricesUpdated is null || gu > ls.GoldPricesUpdated))
        {
            ls.GoldPrices = p.GoldPrices.Clone(); ls.GoldPricesUpdated = gu;
        }
        if (!household && !IsPro(state) && ValidateProCode(p.ProCode)) ls.ProCode = p.ProCode.Trim().ToUpperInvariant();
        var srcIds = new HashSet<string>(src.Tx.Select(t => t.Id));
        if (Money.Currencies.Contains(p.SrcCur) && p.SrcCur != Cur(state) && state.Tx.All(t => srcIds.Contains(t.Id))) ls.Currency = p.SrcCur;
        return new ImportResult(added, updated);
    }

    /// <summary>
    /// Restore a backup (v1 or v2 JSON, from C# or the JS prototype). The WHOLE payload is validated first (shapes, types,
    /// references); any problem → err_backup and state is untouched. Merge by id: incoming wins unless older by UpdatedAt
    /// (recurring rules never rewind NextDate). Members merged, newer gold prices adopted, Pro code adopted if this device
    /// isn't Pro, currency adopted when this device has no other data.
    /// </summary>
    public ImportResult ImportJson(WafraState state, string json) => MergeInto(state, ReadPayload(state, json), household: false);

    /// <summary>
    /// Household sync: same validation as ImportJson, then per-record last-write-wins (UpdatedAt, tie → DeviceId ordinal;
    /// exact tie keeps the local copy). Tombstones propagate. Never copies the partner's Pro code. Idempotent.
    /// </summary>
    public ImportResult MergeHousehold(WafraState state, string json) => MergeInto(state, ReadPayload(state, json), household: true);

    /// <summary>Physically removes soft-deleted records whose UpdatedAt is older than olderThan. Returns how many were removed.</summary>
    public static int Purge(WafraState state, DateTimeOffset olderThan)
    {
        bool Old(SyncEntity x) => x.Deleted && x.UpdatedAt < olderThan;
        return state.Settings.Members.RemoveAll(Old) + state.Categories.RemoveAll(Old) + state.Wallets.RemoveAll(Old)
            + state.Tx.RemoveAll(Old) + state.Recurring.RemoveAll(Old) + state.Goals.RemoveAll(Old) + state.GoalTx.RemoveAll(Old)
            + state.Debts.RemoveAll(Old) + state.DebtPayments.RemoveAll(Old) + state.Loans.RemoveAll(Old) + state.Assets.RemoveAll(Old);
    }

    // ================================================================ csv
    private static string CsvCell(string? v)
    {
        var s = v ?? "";
        if (s.Length > 0 && s[0] is '=' or '+' or '-' or '@' or '\t' or '\r') s = "'" + s; // formula-injection guard
        return s.IndexOfAny(new[] { '"', ',', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    /// <summary>date,type,category,amount,note sorted by date; bounds inclusive; transfers show "From → To"; CRLF; no BOM.</summary>
    public static string ToCsv(WafraState state, DateOnly? from = null, DateOnly? to = null)
    {
        var c = Cur(state);
        var rows = Live(state.Tx).Where(t => (from is null || t.Date >= from) && (to is null || t.Date <= to)).OrderBy(t => t.Date);
        var sb = new StringBuilder("date,type,category,amount,note\r\n");
        foreach (var t in rows)
        {
            var cat = t.Type == TxType.Transfer
                ? (FindAny(state.Wallets, t.WalletId)?.Name ?? "") + " → " + (FindAny(state.Wallets, t.ToWalletId)?.Name ?? "")
                : CategoryName(state, t.CatId);
            var type = t.Type switch { TxType.Income => "income", TxType.Transfer => "transfer", _ => "expense" };
            sb.Append(string.Join(",", new[] { t.Date.ToIso(), type, cat, Money.Format(t.Amount, c), t.Note }.Select(CsvCell))).Append("\r\n");
        }
        return sb.ToString();
    }

    // ================================================================ demo
    private static Func<double> Mulberry32(uint seed) => () =>
    {
        seed = unchecked(seed + 0x6D2B79F5);
        var t = seed;
        t = unchecked((t ^ (t >> 15)) * (t | 1));
        t ^= unchecked(t + (t ^ (t >> 7)) * (t | 61));
        return (t ^ (t >> 14)) / 4294967296.0;
    };

    /// <summary>
    /// Demo for a married couple in Amman (Omar &amp; Sara), from the 1st of the month two months back to today.
    /// Deterministic demo_* ids (same ids and amounts as the JS prototype; loading twice adds nothing). Bypasses Pro limits.
    /// Returns counts added per collection.
    /// </summary>
    public Dictionary<string, int> LoadDemo(WafraState state, DateOnly? today = null)
    {
        var t0 = today ?? Today;
        Migrate(state);
        var c = Cur(state); var ar = state.Settings.Lang != "en";
        string L(string en, string a) => ar ? a : en;
        decimal R(decimal x) => Money.Round(x, c);
        var fresh = !state.Tx.Any();
        int[] Counts() => new[] { state.Categories.Count, state.Wallets.Count, state.Tx.Count, state.Recurring.Count, state.Goals.Count,
            state.GoalTx.Count, state.Debts.Count, state.DebtPayments.Count, state.Loans.Count, state.Assets.Count };
        var before = Counts();
        var from = IsoDate.MonthRange(t0.AddMonths(-2)).From;
        var s = state.Settings;

        if (fresh) s.Members = new();
        foreach (var (id, name) in new[] { ("demo_m_omar", L("Omar", "عمر")), ("demo_m_sara", L("Sara", "سارة")) })
            if (FindAny(s.Members, id) is null) AddRecord(state, s.Members, new Member { Id = id, Name = name });
        if (fresh || Find(s.Members, s.CurrentMemberId) is null) s.CurrentMemberId = "demo_m_omar";
        const string OMAR = "demo_m_omar", SARA = "demo_m_sara";

        var bank = FindAny(state.Wallets, "w_bank");
        if (bank is null) bank = AddRecord(state, state.Wallets, new Wallet { Id = "w_bank", Name = "", Kind = WalletKind.Bank, Icon = "🏦" });
        if (fresh)
        {
            bank.Name = L("Arab Bank", "البنك العربي"); bank.Archived = false;
            if (bank.OpeningBalance == 0) bank.OpeningBalance = R(1350);
            Touch(state, bank);
        }
        var cash = FindAny(state.Wallets, "w_cash");
        if (cash is null) cash = AddRecord(state, state.Wallets, new Wallet { Id = "w_cash", Name = L("Cash", "نقدي"), Kind = WalletKind.Cash, Icon = "💵" });
        if (fresh && cash.OpeningBalance == 0) { cash.OpeningBalance = R(45); Touch(state, cash); }
        if (FindAny(state.Wallets, "demo_w_cliq") is null)
            AddRecord(state, state.Wallets, new Wallet { Id = "demo_w_cliq", Name = L("CliQ wallet", "محفظة كليك"), Kind = WalletKind.Ewallet, OpeningBalance = R(15), Icon = "📱" });

        foreach (var cat in DefaultCategories()) if (FindAny(state.Categories, cat.Id) is null) AddRecord(state, state.Categories, cat);
        var budgets = new (string, decimal)[] { ("cat_groceries", 170), ("cat_fastfood", 35), ("cat_coffee", 25), ("cat_transport", 40),
            ("cat_bills", 60), ("cat_rent", 250), ("cat_loan", 180), ("cat_subs", 10), ("cat_shopping", 35), ("cat_health", 15),
            ("cat_family", 30), ("cat_entertainment", 25) };
        foreach (var (id, b) in budgets)
        {
            var cat = GetCategory(state, id);
            if (cat is not null && cat.Budget == 0) { cat.Budget = R(b); Touch(state, cat); }
        }

        s.GoldPrices = new GoldPrices { K24 = R(93.5m), K21 = R(81.8m), K18 = R(70.1m) };
        s.GoldPricesUpdated = t0;

        var created = IsoDate.LocalNoonStamp(from);
        foreach (var (id, name, icon, target, deadline, auto) in new (string, string, string, decimal, DateOnly?, decimal?)[]
        {
            ("demo_goal_laptop", L("Laptop", "لابتوب"), "💻", 600, t0.AddMonths(2), null),
            ("demo_goal_hajj", L("Hajj / Umrah fund", "صندوق الحج والعمرة"), "🕋", 3500, t0.AddMonths(24), null),
            ("demo_goal_emergency", L("Emergency fund", "صندوق الطوارئ"), "🛟", 2000, null, 50),
        })
        {
            if (FindAny(state.Goals, id) is not null) continue;
            AddRecord(state, state.Goals, new Goal { Id = id, Name = name, Icon = icon, Target = R(target), Created = created,
                WalletId = "w_bank", Deadline = deadline, AutoMonthly = auto is decimal a ? R(a) : null });
        }
        foreach (var (id, goalId, amount, date) in new (string, string, decimal, DateOnly)[]
        {
            ("demo_gtx_laptop_1", "demo_goal_laptop", 70, from.AddDays(3)), ("demo_gtx_laptop_2", "demo_goal_laptop", 50, from.AddDays(33)),
            ("demo_gtx_hajj_1", "demo_goal_hajj", 300, from.AddDays(1)), ("demo_gtx_hajj_2", "demo_goal_hajj", 100, from.AddDays(31)),
        })
            if (date <= t0 && FindAny(state.GoalTx, id) is null)
                AddRecord(state, state.GoalTx, new GoalTx { Id = id, GoalId = goalId, Amount = R(amount), Date = date,
                    Note = L("Saved from salary", "توفير من الراتب"), WalletId = "w_bank" });

        foreach (var r in new[]
        {
            new Recurring { Id = "demo_rec_salary_omar", Type = TxType.Income, CatId = "cat_salary", Amount = 650, Day = 1, MemberId = OMAR, Note = L("Omar salary", "راتب عمر") },
            new Recurring { Id = "demo_rec_salary_sara", Type = TxType.Income, CatId = "cat_salary", Amount = 480, Day = 1, MemberId = SARA, Note = L("Sara salary", "راتب سارة") },
            new Recurring { Id = "demo_rec_rent", Type = TxType.Expense, CatId = "cat_rent", Amount = 250, Day = 2, MemberId = OMAR, Note = L("Apartment rent", "إيجار الشقة") },
            new Recurring { Id = "demo_rec_internet", Type = TxType.Expense, CatId = "cat_bills", Amount = 25, Day = 10, MemberId = SARA, Note = L("Home fiber internet", "إنترنت فايبر للبيت") },
            new Recurring { Id = "demo_rec_emergency", Kind = RecurringKind.Goal, GoalId = "demo_goal_emergency", Amount = 50, Day = 2, Note = L("Emergency fund", "صندوق الطوارئ") },
        })
        {
            if (FindAny(state.Recurring, r.Id) is not null) continue;
            r.Amount = R(r.Amount); r.Freq = RecurrenceFreq.Monthly; r.WalletId = "w_bank";
            r.NextDate = FirstOccurrence(RecurrenceFreq.Monthly, r.Day, from); r.RemainingCount = null; r.Active = true;
            AddRecord(state, state.Recurring, r);
        }

        if (FindAny(state.Loans, "demo_loan_car") is null)
        {
            var ls = from.AddMonths(-10);
            var loanStart = new DateOnly(ls.Year, ls.Month, 5);
            var nd = loanStart; var paid = 0;
            while (nd < from) { paid++; nd = NextOccurrence(RecurrenceFreq.Monthly, 5, nd); }
            AddRecord(state, state.Recurring, new Recurring { Id = "demo_rec_car", Kind = RecurringKind.Tx, Type = TxType.Expense,
                CatId = "cat_loan", Amount = R(180), Note = L("Car loan installment", "قسط السيارة"), Freq = RecurrenceFreq.Monthly, Day = 5,
                WalletId = "w_bank", MemberId = OMAR, NextDate = nd, RemainingCount = 48 - paid, Active = true, LoanId = "demo_loan_car" });
            AddRecord(state, state.Loans, new Loan { Id = "demo_loan_car", Name = L("Car loan", "قرض السيارة"), Lender = L("Arab Bank", "البنك العربي"),
                MonthlyPayment = R(180), TotalMonths = 48, StartDate = loanStart, WalletId = "w_bank", CatId = "cat_loan", RecurringId = "demo_rec_car" });
        }
        PostDueRecurring(state, t0);

        var rnd = Mulberry32(Fnv1a("demo" + t0.ToIso()));
        decimal Amt(double lo, double hi) => R((decimal)(JsRound((lo + rnd() * (hi - lo)) * 20) / 20));
        string Pick(params string[] arr) => arr[(int)Math.Floor(rnd() * arr.Length)];
        string Who() => rnd() < 0.55 ? OMAR : SARA;
        var n = 0;
        void Put(DateOnly date, string catId, decimal amount, string note, string walletId, string? memberId = null)
        {
            AddTx(state, new TxInput { Id = "demo_tx_" + date.ToIso() + "_" + (n++), Type = TxType.Expense, Amount = amount, CatId = catId,
                Note = note, Date = date, WalletId = walletId, MemberId = memberId ?? Who() });
        }
        void Move(DateOnly date, string fromW, string toW, decimal amount, string note, string memberId)
        {
            AddTransfer(state, new TransferInput { Id = "demo_tr_" + date.ToIso() + "_" + (n++), FromWalletId = fromW, ToWalletId = toW,
                Amount = amount, Date = date, Note = note, MemberId = memberId });
        }
        for (var d = from; d <= t0; d = d.AddDays(1))
        {
            n = 0;
            var dow = IsoDate.DayOfWeek(d); var dom = d.Day; // Jordan work week: Sun(0)–Thu(4); weekend Fri(5)/Sat(6)
            if (dom == 3 || dom == 17) Move(d, "w_bank", "w_cash", R(100), L("ATM withdrawal", "سحب من الصراف"), OMAR);
            if (dom == 4) Move(d, "w_bank", "demo_w_cliq", R(30), L("Top-up CliQ", "تعبئة كليك"), SARA);
            if (dow == 5 || dow == 2) Put(d, "cat_groceries", Amt(12, 26), Pick(L("Supermarket", "مشتريات السوبرماركت"), L("Vegetables & fruit", "خضار وفواكه"), L("Weekly groceries", "مقاضي الأسبوع")), "w_bank");
            if (rnd() < 0.3) Put(d, "cat_fastfood", Amt(2, 5.5), Pick(L("Falafel & hummus", "فلافل وحمص"), L("Shawarma", "شاورما"), L("Mansaf sandwich", "ساندويش"), L("Zinger meal", "وجبة زنجر")), "w_cash");
            if (rnd() < 0.5) Put(d, "cat_coffee", Amt(0.75, 2), Pick(L("Coffee", "قهوة"), L("Karak tea", "شاي كرك"), L("Nescafe on the way", "نسكافيه عالطريق")), "demo_w_cliq");
            if (dow <= 4 && rnd() < 0.6) Put(d, "cat_transport", Amt(1, 3), Pick(L("Taxi", "تكسي"), L("Bus", "باص"), L("Ride to work", "توصيلة للدوام")), "w_cash");
            if (dom == 6) Put(d, "cat_bills", R(8), L("Mobile top-up", "شحن رصيد الموبايل"), "w_cash", OMAR);
            if (dom == 15) Put(d, "cat_bills", Amt(18, 28), L("Electricity bill", "فاتورة الكهرباء"), "w_bank", SARA);
            if (dom == 12) Put(d, "cat_subs", R(6), L("Streaming subscription", "اشتراك منصة أفلام"), "w_bank", SARA);
            if (dow == 5 && rnd() < 0.4) Put(d, "cat_family", Amt(5, 12), Pick(L("Knafeh for family visit", "كنافة لزيارة الأهل"), L("Sweets for parents", "حلويات للأهل")), "w_cash");
            if (dow == 4 && rnd() < 0.4) Put(d, "cat_entertainment", Amt(4, 9), Pick(L("Coffee with friends", "قعدة مع الأصحاب"), L("Cinema", "سينما")), "w_cash");
            if (rnd() < 0.05) Put(d, "cat_shopping", Amt(8, 25), Pick(L("Clothes", "ملابس"), L("Household items", "أغراض للبيت")), "w_bank");
            if (rnd() < 0.04) Put(d, "cat_health", Amt(3, 10), L("Pharmacy", "صيدلية"), "w_cash");
        }

        if (FindAny(state.Debts, "demo_debt_ahmad") is null)
            AddRecord(state, state.Debts, new Debt { Id = "demo_debt_ahmad", Person = L("Ahmad", "أحمد"), Phone = "0790000000", Direction = DebtDirection.Lent,
                Amount = R(50), Date = t0.AddDays(-40), DueDate = t0.AddDays(-10), Note = L("Lent for car repair", "دين لتصليح السيارة"), WalletId = "w_cash" });
        if (FindAny(state.Debts, "demo_debt_khaled") is null)
            AddRecord(state, state.Debts, new Debt { Id = "demo_debt_khaled", Person = L("Khaled", "خالد"), Phone = "", Direction = DebtDirection.Borrowed,
                Amount = R(20), Date = t0.AddDays(-12), DueDate = t0.AddDays(10), Note = L("Paid for my lunch", "دفع عني الغدا"), WalletId = "w_cash" });

        if (FindAny(state.Assets, "demo_asset_gold") is null)
            AddRecord(state, state.Assets, new Asset { Id = "demo_asset_gold", Kind = AssetKind.Gold, Name = L("Wedding gold", "ذهب العرس"),
                Grams = 30, Karat = 21, Date = t0.AddMonths(-30), Note = "" });
        if (FindAny(state.Assets, "demo_asset_flat") is null)
            AddRecord(state, state.Assets, new Asset { Id = "demo_asset_flat", Kind = AssetKind.Property, Name = L("Apartment", "الشقة"),
                Value = R(60000), PurchaseValue = R(52000), Date = t0.AddMonths(-60), Note = L("Family apartment (estimate)", "شقة العائلة (تقدير)") });

        var after = Counts();
        var res = new Dictionary<string, int>();
        for (var i = 0; i < CollectionKeys.Length; i++) res[CollectionKeys[i]] = after[i] - before[i];
        return res;
    }
}

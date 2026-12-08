using System.Globalization;
using System.Security.Cryptography;

namespace Wafra.Core;

/// <summary>
/// Port of app/core.js (1:1 semantics, PascalCase). Stateless apart from the injected <see cref="IClock"/>:
/// every method takes the <see cref="WafraState"/> it reads/mutates as the first argument, exactly like core.js.
/// Optional "today" arguments default to Clock.Today. Pure helpers with no state/clock are static.
/// Sync-ready: every mutation stamps UpdatedAt/DeviceId; deletes are soft (Deleted = true) and every query ignores
/// deleted records. Invalid input throws <see cref="DomainException"/> with the same err_* codes as JS.
/// </summary>
public sealed partial class WafraService
{
    public const int StateVersion = 2;
    public const int MaxText = 200;
    public static readonly WafraLimits Limits = new(FreeGoals: 2, FreeRecurring: 6, FreeWallets: 3, FreeDebts: 3, FreeMembers: 2, FreeAssets: 0);
    public static IReadOnlyList<string> Currencies => Money.Currencies;

    public IClock Clock { get; }
    private readonly IEntitlementVerifier? _verifier;
    private readonly Func<bool>? _proOverride;
    /// <param name="verifier">Pro entitlement verifier (WebCrypto on web, EcdsaEntitlementVerifier on native). null = codes can never unlock Pro.</param>
    /// <param name="proOverride">Host entitlement source (e.g. native beta "Pro free", later store purchases). When it returns true,
    /// every free limit is lifted (see <see cref="HasPro"/>). Evaluated on each check, so it can change at runtime.</param>
    public WafraService(IClock? clock = null, IEntitlementVerifier? verifier = null, Func<bool>? proOverride = null)
    {
        Clock = clock ?? SystemClock.Instance; _verifier = verifier; _proOverride = proOverride;
    }

    /// <summary>
    /// Effective Pro for THIS service: the host override (proOverride) OR a verified signed code (static <see cref="IsPro"/>).
    /// Every limit check (goals, recurring, wallets, debts, members, assets) uses this. UI: use HasPro, not IsPro, to show Pro state.
    /// </summary>
    public bool HasPro(WafraState state) => _proOverride?.Invoke() == true || IsPro(state);

    private DateOnly Today => Clock.Today;
    private string NowStamp() => IsoDate.Stamp(Clock.Now);

    // ================================================================ helpers
    private static DomainException Fail(string code, string? detail = null) => new(code, detail);

    private static long _uidCounter;
    /// <summary>Unique id (time base36 + counter + random), same shape as JS uid().</summary>
    public static string Uid()
    {
        var c = Interlocked.Increment(ref _uidCounter) % 1679616;
        Span<byte> b = stackalloc byte[8];
        RandomNumberGenerator.Fill(b);
        var rnd = Base36(BitConverter.ToUInt32(b[..4])) + Base36(BitConverter.ToUInt32(b[4..]));
        return Base36((ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) + Base36((ulong)c) + rnd[..Math.Min(8, rnd.Length)];
    }

    internal static string Base36(ulong v)
    {
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (v == 0) return "0";
        var buf = new char[16]; var i = buf.Length;
        while (v > 0) { buf[--i] = digits[(int)(v % 36)]; v /= 36; }
        return new string(buf, i, buf.Length - i);
    }

    public static string Cur(WafraState state) =>
        string.IsNullOrEmpty(state?.Settings?.Currency) ? "JOD" : state.Settings.Currency;

    /// <summary>Validated positive amount, rounded to the state's currency (JS money()).</summary>
    private static decimal Amount(WafraState state, decimal amount)
    {
        var a = Money.ParseAmount(amount, Cur(state));
        if (a <= 0) throw Fail(ErrorCodes.Amount);
        return a;
    }

    internal static string CleanText(string? t)
    {
        if (t is null) return "";
        var s = t.Trim();
        return s.Length > MaxText ? s[..MaxText] : s;
    }

    /// <summary>Live (non-deleted) record by id.</summary>
    public static T? Find<T>(IEnumerable<T> list, string? id) where T : SyncEntity
    {
        if (id is null) return null;
        foreach (var x in list) if (!x.Deleted && x.Id == id) return x;
        return null;
    }
    /// <summary>Any record by id, including soft-deleted ones (idempotency checks).</summary>
    public static T? FindAny<T>(IEnumerable<T> list, string? id) where T : SyncEntity
    {
        if (id is null) return null;
        foreach (var x in list) if (x.Id == id) return x;
        return null;
    }
    public static IEnumerable<T> Live<T>(IEnumerable<T> list) where T : SyncEntity => list.Where(x => !x.Deleted);

    /// <summary>Stamps UpdatedAt (strictly increasing per record) and DeviceId.</summary>
    private void Touch(WafraState state, SyncEntity e)
    {
        var now = Clock.Now.ToUniversalTime();
        e.UpdatedAt = now > e.UpdatedAt ? now : e.UpdatedAt.AddTicks(1);
        e.DeviceId = state.Settings?.DeviceId ?? "";
    }
    private T AddRecord<T>(WafraState state, List<T> list, T item) where T : SyncEntity
    {
        Touch(state, item);
        list.Add(item);
        return item;
    }
    private void SoftDelete(WafraState state, SyncEntity e)
    {
        e.Deleted = true;
        Touch(state, e);
    }

    public static Category? GetCategory(WafraState state, string? catId) => Find(state.Categories, catId);
    public static Wallet? GetWallet(WafraState state, string? id) => Find(state.Wallets, id);

    public static string CategoryName(WafraState state, string? catId, string? lang = null)
    {
        var c = GetCategory(state, catId);
        if (c is null) return "";
        return (c.Name ?? new LocalizedText()).Get(lang ?? state.Settings?.Lang ?? "ar");
    }

    private static void CheckTypeCat(WafraState state, TxType? type, string? catId)
    {
        if (type is not (TxType.Expense or TxType.Income)) throw Fail(ErrorCodes.Type);
        var c = GetCategory(state, catId);
        if (c is null || c.Type != type) throw Fail(ErrorCodes.Category);
    }

    private static string WalletOrDefault(WafraState state, string? walletId)
    {
        if (string.IsNullOrEmpty(walletId))
        {
            var w = Live(state.Wallets).FirstOrDefault(x => !x.Archived) ?? Live(state.Wallets).FirstOrDefault();
            return w?.Id ?? throw Fail(ErrorCodes.Wallet);
        }
        if (GetWallet(state, walletId) is null) throw Fail(ErrorCodes.Wallet);
        return walletId;
    }

    private static string MemberOrDefault(WafraState state, string? memberId)
    {
        var id = string.IsNullOrEmpty(memberId) ? state.Settings.CurrentMemberId : memberId;
        if (Find(state.Settings.Members, id) is null) throw Fail(ErrorCodes.Member);
        return id;
    }

    public Category SetBudget(WafraState state, string catId, decimal amount)
    {
        var c = GetCategory(state, catId);
        if (c is null || c.Type != TxType.Expense) throw Fail(ErrorCodes.Category);
        c.Budget = Money.ParseAmount(amount, Cur(state));
        Touch(state, c);
        return c;
    }

    // ================================================================ currency (W05)
    /// <summary>
    /// The ledger currency is locked once ANY monetary data exists (also soft-deleted rows, which may sync back):
    /// transactions, recurring rules, goals and contributions, debts and payments, loans, assets, non-zero wallet opening
    /// balances, category budgets or gold prices. Changing it would relabel history and change precision.
    /// </summary>
    public static bool CanChangeCurrency(WafraState state) =>
        state.Tx.Count == 0 && state.Recurring.Count == 0 && state.Goals.Count == 0 && state.GoalTx.Count == 0
        && state.Debts.Count == 0 && state.DebtPayments.Count == 0 && state.Loans.Count == 0 && state.Assets.Count == 0
        && state.Wallets.All(w => w.OpeningBalance == 0) && state.Categories.All(c => c.Budget == 0)
        && (state.Settings.GoldPrices is not { } gp || (gp.K24 == 0 && gp.K21 == 0 && gp.K18 == 0));

    /// <summary>Sets the ledger currency (one of <see cref="Currencies"/>). Locked ledger or unknown currency → err_currency. Same currency = no-op.</summary>
    public static string SetCurrency(WafraState state, string currency)
    {
        var c = (currency ?? "").Trim().ToUpperInvariant();
        if (!Money.Currencies.Contains(c)) throw Fail(ErrorCodes.Currency);
        if (c == Cur(state).ToUpperInvariant()) return c;
        if (!CanChangeCurrency(state)) throw Fail(ErrorCodes.Currency);
        state.Settings.Currency = c;
        return c;
    }

    // ================================================================ parsing (static)
    /// <inheritdoc cref="Money.ParseAmount(string?, string?)"/>
    public static decimal ParseAmount(string? input, string? currency = "JOD") => Money.ParseAmount(input, currency);
    public static decimal ParseAmount(decimal input, string? currency = "JOD") => Money.ParseAmount(input, currency);

    /// <summary>
    /// Safe calculator: + − × ÷ (also - * / –), parentheses, unary ±, decimals, Arabic digits, ',' thousands.
    /// Precedence × ÷ before + −, left-associative. No eval. Result rounded to 12 significant digits. Throws err_expr.
    /// </summary>
    public static decimal EvalExpr(string? str)
    {
        if (str is null) throw Fail(ErrorCodes.Expr);
        var s = Money.NormalizeDigits(str);
        if (s.Length == 0 || s.Length > 200) throw Fail(ErrorCodes.Expr);
        var toks = new List<(char T, decimal V)>();
        var i = 0;
        while (i < s.Length)
        {
            var ch = s[i];
            if (ch is (>= '0' and <= '9') or '.' or ',')
            {
                var j = i;
                while (j < s.Length && s[j] is (>= '0' and <= '9') or '.' or ',') j++;
                var raw = s[i..j];
                if (!Money.NumRe().IsMatch(raw)) throw Fail(ErrorCodes.Expr);
                var cleaned = raw.Replace(",", "");
                if (cleaned.EndsWith('.')) cleaned += "0";
                if (cleaned.StartsWith('.')) cleaned = "0" + cleaned;
                if (!decimal.TryParse(cleaned, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v)) throw Fail(ErrorCodes.Expr);
                toks.Add(('n', v));
                i = j; continue;
            }
            char op = ch switch
            {
                '+' => '+', '-' or '−' or '–' => '-', '*' or '×' => '*', '/' or '÷' => '/', '(' => '(', ')' => ')',
                _ => throw Fail(ErrorCodes.Expr),
            };
            toks.Add((op, 0)); i++;
        }
        var pos = 0;
        char Peek() => pos < toks.Count ? toks[pos].T : '\0';
        decimal Expr()
        {
            var v = Term();
            while (Peek() is '+' or '-') { var o = toks[pos++].T; var r = Term(); v = o == '+' ? v + r : v - r; }
            return v;
        }
        decimal Term()
        {
            var v = Factor();
            while (Peek() is '*' or '/')
            {
                var o = toks[pos++].T; var r = Factor();
                if (o == '/') { if (r == 0) throw Fail(ErrorCodes.Expr); v /= r; } else v *= r;
            }
            return v;
        }
        decimal Factor()
        {
            var p = Peek();
            if (p == '-') { pos++; return -Factor(); }
            if (p == '+') { pos++; return Factor(); }
            if (p == 'n') return toks[pos++].V;
            if (p == '(') { pos++; var v = Expr(); if (Peek() != ')') throw Fail(ErrorCodes.Expr); pos++; return v; }
            throw Fail(ErrorCodes.Expr);
        }
        decimal outV;
        try { outV = Expr(); }
        catch (OverflowException) { throw Fail(ErrorCodes.Expr); }
        if (pos != toks.Count) throw Fail(ErrorCodes.Expr);
        if (outV == 0) return 0m;
        var r12 = decimal.Parse(outV.ToString("E11", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
        return Money.Normalize(r12);
    }

    // ================================================================ state & migration
    private static readonly (string Id, TxType Type, string En, string Ar, string Icon, CategoryKind Kind)[] DefaultCategoryRows =
    {
        ("cat_food", TxType.Expense, "Food", "طعام", "🍔", CategoryKind.Daily),
        ("cat_fastfood", TxType.Expense, "Fast food", "وجبات سريعة", "🍟", CategoryKind.Daily),
        ("cat_coffee", TxType.Expense, "Coffee", "قهوة", "☕", CategoryKind.Daily),
        ("cat_groceries", TxType.Expense, "Groceries", "البقالة", "🛒", CategoryKind.Daily),
        ("cat_transport", TxType.Expense, "Transport", "مواصلات", "🚗", CategoryKind.Daily),
        ("cat_bills", TxType.Expense, "Bills", "فواتير", "💡", CategoryKind.Monthly),
        ("cat_rent", TxType.Expense, "Rent", "إيجار", "🏠", CategoryKind.Monthly),
        ("cat_loan", TxType.Expense, "Loan installment", "قسط القرض", "🏦", CategoryKind.Monthly),
        ("cat_subs", TxType.Expense, "Subscriptions", "اشتراكات", "📺", CategoryKind.Monthly),
        ("cat_shopping", TxType.Expense, "Shopping", "تسوّق", "🛍️", CategoryKind.Daily),
        ("cat_health", TxType.Expense, "Health", "صحة", "💊", CategoryKind.Daily),
        ("cat_family", TxType.Expense, "Family", "العائلة", "👨‍👩‍👧", CategoryKind.Daily),
        ("cat_entertainment", TxType.Expense, "Entertainment", "ترفيه", "🎉", CategoryKind.Daily),
        ("cat_other", TxType.Expense, "Other", "أخرى", "📦", CategoryKind.Daily),
        ("cat_salary", TxType.Income, "Salary", "الراتب", "💼", CategoryKind.Monthly),
        ("cat_side", TxType.Income, "Side income", "دخل إضافي", "💵", CategoryKind.Daily),
        ("cat_gift", TxType.Income, "Gift", "هدية", "🎁", CategoryKind.Daily),
        ("cat_freelance", TxType.Income, "Freelance", "عمل حر", "💻", CategoryKind.Daily),
        ("cat_rental", TxType.Income, "Rental income", "إيجار عقار", "🏘️", CategoryKind.Monthly),
        ("cat_business", TxType.Income, "Business", "تجارة/مشروع", "🏪", CategoryKind.Daily),
        ("cat_allowance", TxType.Income, "Allowance", "مصروف/إعانة", "🤲", CategoryKind.Monthly),
        ("cat_other_income", TxType.Income, "Other income", "دخل آخر", "💰", CategoryKind.Daily),
    };

    public static List<Category> DefaultCategories() => DefaultCategoryRows.Select(c => new Category
    {
        Id = c.Id, Type = c.Type, Name = new LocalizedText(c.En, c.Ar), Icon = c.Icon, Budget = 0, Kind = c.Kind, Archived = false,
    }).ToList();

    private static List<Wallet> DefaultWallets(string lang)
    {
        var ar = lang != "en";
        return new()
        {
            new Wallet { Id = "w_cash", Name = ar ? "نقدي" : "Cash", Kind = WalletKind.Cash, OpeningBalance = 0, Icon = "💵" },
            new Wallet { Id = "w_bank", Name = ar ? "البنك" : "Bank", Kind = WalletKind.Bank, OpeningBalance = 0, Icon = "🏦" },
        };
    }

    /// <summary>Fresh v2 state (default categories, Cash + Bank wallets, member "Me"), with a new Settings.DeviceId.</summary>
    public static WafraState DefaultState(string? lang = "ar")
    {
        var l = lang == "en" ? "en" : "ar";
        return new WafraState
        {
            Version = StateVersion,
            Settings = new Settings
            {
                Lang = l, Currency = "JOD", ProCode = "", Onboarded = false,
                Members = new() { new Member { Id = "m_me", Name = l == "ar" ? "أنا" : "Me" } },
                CurrentMemberId = "m_me", GoldPrices = new(), GoldPricesUpdated = null, OpenOnKeypad = true,
                DeviceId = Uid(), Notifications = DefaultNotifications(),
            },
            Categories = DefaultCategories(),
            Wallets = DefaultWallets(l),
        };
    }

    private static CategoryKind DefaultKind(string id)
    {
        foreach (var c in DefaultCategoryRows) if (c.Id == id) return c.Kind;
        return CategoryKind.Daily;
    }

    /// <summary>v1 → v2 (and repair of missing fields). Idempotent; mutates and returns state (null → DefaultState('ar')).
    /// W08: a state written by a newer app (Version &gt; StateVersion) throws err_newer_version and is left untouched (never re-stamped).</summary>
    public static WafraState Migrate(WafraState? state) => state is null ? DefaultState("ar") : MigrateInto(state, true);

    internal static WafraState MigrateInto(WafraState state, bool addDefaults)
    {
        if (state.Version > StateVersion) throw Fail(ErrorCodes.NewerVersion);
        var lang = state.Settings?.Lang == "en" ? "en" : "ar";
        var d = DefaultState(lang);
        state.Settings ??= d.Settings;
        var s = state.Settings;
        if (string.IsNullOrEmpty(s.Lang)) s.Lang = lang;
        if (string.IsNullOrEmpty(s.Currency)) s.Currency = "JOD";
        s.ProCode ??= "";
        s.CurrentMemberId ??= "";
        if (s.Members is null || s.Members.Count == 0) s.Members = d.Settings.Members;
        if (Find(s.Members, s.CurrentMemberId) is null)
            s.CurrentMemberId = (Live(s.Members).FirstOrDefault() ?? s.Members[0]).Id;
        s.GoldPrices ??= new GoldPrices();
        s.SetupProgress ??= new();
        MigrateNotifications(s);
        if (addDefaults && string.IsNullOrEmpty(s.DeviceId)) s.DeviceId = Uid();
        state.Categories ??= new(); state.Wallets ??= new(); state.Tx ??= new(); state.Recurring ??= new();
        state.Goals ??= new(); state.GoalTx ??= new(); state.Debts ??= new(); state.DebtPayments ??= new();
        state.Loans ??= new(); state.Assets ??= new();
        state.SmsSenders ??= new(); state.PendingCaptures ??= new(); state.CaptureRules ??= new();
        if (addDefaults)
        {
            foreach (var c in d.Categories) if (FindAny(state.Categories, c.Id) is null) state.Categories.Add(c);
            if (state.Wallets.Count == 0) state.Wallets = d.Wallets;
        }
        var firstWallet = state.Wallets.Count > 0 ? state.Wallets[0].Id : "w_cash";
        var cashId = FindAny(state.Wallets, "w_cash") is not null || !addDefaults ? "w_cash" : firstWallet;
        foreach (var c in state.Categories)
        {
            if (c is null) continue;
            if (c.Kind is not (CategoryKind.Daily or CategoryKind.Monthly)) c.Kind = DefaultKind(c.Id);
            c.Name ??= new LocalizedText();
        }
        foreach (var t in state.Tx)
        {
            if (t is null) continue;
            if (string.IsNullOrEmpty(t.WalletId)) t.WalletId = cashId;
            if (string.IsNullOrEmpty(t.MemberId)) t.MemberId = s.CurrentMemberId;
            if (t.Type == TxType.Transfer) t.CatId = null;
        }
        foreach (var r in state.Recurring)
        {
            if (r is null) continue;
            if (string.IsNullOrEmpty(r.WalletId)) r.WalletId = cashId;
        }
        MigrateLegacyCheckIns(state);
        // W40 single-ledger safety — only for a ledger being loaded, never for an incoming backup/merge payload (W43: the payload's
        // original versions must meet the local ones first; MergeChecked reconciles the merged result)
        if (addDefaults) ReconcileVariableConfirmations(state);
        state.Version = StateVersion;
        return state;
    }

    // ================================================================ members
    public Member AddMember(WafraState state, string? name)
    {
        if (Live(state.Settings.Members).Count() >= Limits.FreeMembers && !HasPro(state)) throw Fail(ErrorCodes.ProRequired);
        var n = CleanText(name);
        if (n.Length == 0) throw Fail(ErrorCodes.Member);
        return AddRecord(state, state.Settings.Members, new Member { Id = Uid(), Name = n });
    }

    public Member RenameMember(WafraState state, string id, string? name)
    {
        var m = Find(state.Settings.Members, id) ?? throw Fail(ErrorCodes.NotFound);
        var n = CleanText(name);
        if (n.Length == 0) throw Fail(ErrorCodes.Member);
        m.Name = n;
        Touch(state, m);
        return m;
    }

    public string SetCurrentMember(WafraState state, string id)
    {
        if (Find(state.Settings.Members, id) is null) throw Fail(ErrorCodes.Member);
        state.Settings.CurrentMemberId = id;
        return id;
    }

    // ================================================================ wallets
    public static IEnumerable<Wallet> ActiveWallets(WafraState state) => Live(state.Wallets).Where(w => !w.Archived);

    private static string WalletIcon(WalletKind k) => k switch
    {
        WalletKind.Cash => "💵", WalletKind.Bank => "🏦", WalletKind.Ewallet => "📱", _ => "💳",
    };

    public Wallet AddWallet(WafraState state, WalletInput input)
    {
        if (ActiveWallets(state).Count() >= Limits.FreeWallets && !HasPro(state)) throw Fail(ErrorCodes.ProRequired);
        var name = CleanText(input.Name);
        if (name.Length == 0 || !Enum.IsDefined(input.Kind)) throw Fail(ErrorCodes.Wallet);
        var w = new Wallet
        {
            Id = Uid(), Name = name, Kind = input.Kind,
            OpeningBalance = input.OpeningBalance is decimal ob ? Money.ParseSigned(ob, Cur(state)) : 0,
            Icon = string.IsNullOrEmpty(input.Icon) ? WalletIcon(input.Kind) : input.Icon,
        };
        return AddRecord(state, state.Wallets, w);
    }

    public Wallet UpdateWallet(WafraState state, string id, WalletPatch patch)
    {
        var w = GetWallet(state, id) ?? throw Fail(ErrorCodes.Wallet);
        var name = patch.Name is not null ? CleanText(patch.Name) : w.Name;
        var kind = patch.Kind ?? w.Kind;
        var icon = patch.Icon is not null ? (patch.Icon.Length > 0 ? patch.Icon : w.Icon) : w.Icon;
        var ob = patch.OpeningBalance is decimal o ? Money.ParseSigned(o, Cur(state)) : w.OpeningBalance;
        if (name.Length == 0 || !Enum.IsDefined(kind)) throw Fail(ErrorCodes.Wallet);
        w.Name = name; w.Kind = kind; w.Icon = icon; w.OpeningBalance = ob;
        Touch(state, w);
        return w;
    }

    /// <summary>Cannot archive the last active wallet; un-archiving respects the free limit.</summary>
    public Wallet ArchiveWallet(WafraState state, string id, bool archived = true)
    {
        var w = GetWallet(state, id) ?? throw Fail(ErrorCodes.Wallet);
        if (archived && !w.Archived && ActiveWallets(state).Count() <= 1) throw Fail(ErrorCodes.Wallet);
        if (!archived && w.Archived && ActiveWallets(state).Count() >= Limits.FreeWallets && !HasPro(state)) throw Fail(ErrorCodes.ProRequired);
        w.Archived = archived;
        Touch(state, w);
        return w;
    }

    /// <summary>
    /// opening + income − expense − transfers out + transfers in − goal deposits + goal withdrawals
    /// − debt lent + repayments received + debt borrowed − repayments paid (rows with that walletId, date ≤ asOf).
    /// </summary>
    public static decimal WalletBalance(WafraState state, string walletId, DateOnly? asOf = null)
    {
        var w = GetWallet(state, walletId) ?? throw Fail(ErrorCodes.Wallet);
        var c = Cur(state);
        bool Ok(DateOnly d) => asOf is null || d <= asOf.Value;
        var m = Money.ToMinor(w.OpeningBalance, c);
        foreach (var t in Live(state.Tx))
        {
            if (!Ok(t.Date)) continue;
            var a = Money.ToMinor(t.Amount, c);
            if (t.Type == TxType.Transfer)
            {
                if (t.WalletId == walletId) m -= a;
                if (t.ToWalletId == walletId) m += a;
            }
            else if (t.WalletId == walletId) m += t.Type == TxType.Income ? a : -a;
        }
        foreach (var g in Live(state.GoalTx)) if (g.WalletId == walletId && Ok(g.Date)) m -= Money.ToMinor(g.Amount, c);
        var dir = new Dictionary<string, DebtDirection>();
        foreach (var d in Live(state.Debts))
        {
            dir[d.Id] = d.Direction;
            if (d.WalletId == walletId && Ok(d.Date)) m += d.Direction == DebtDirection.Lent ? -Money.ToMinor(d.Amount, c) : Money.ToMinor(d.Amount, c);
        }
        foreach (var p in Live(state.DebtPayments))
        {
            if (p.WalletId != walletId || !Ok(p.Date)) continue;
            var lent = dir.TryGetValue(p.DebtId, out var dd) && dd == DebtDirection.Lent;
            m += lent ? Money.ToMinor(p.Amount, c) : -Money.ToMinor(p.Amount, c);
        }
        return Money.FromMinor(m, c);
    }

    /// <summary>Transfer between wallets (type 'transfer', catId null). Same id twice → null.</summary>
    public Tx? AddTransfer(WafraState state, TransferInput input)
    {
        var from = input.FromWalletId; var to = input.ToWalletId;
        if (GetWallet(state, from) is null || GetWallet(state, to) is null || from == to) throw Fail(ErrorCodes.Wallet);
        if (input.Id is not null && FindAny(state.Tx, input.Id) is not null) return null;
        var date = input.Date ?? Today;
        var tx = new Tx
        {
            Id = input.Id ?? Uid(), Type = TxType.Transfer, Amount = Amount(state, input.Amount), CatId = null,
            WalletId = from, ToWalletId = to, MemberId = MemberOrDefault(state, input.MemberId),
            Note = CleanText(input.Note), Date = date, Created = NowStamp(), Source = TxSources.Manual,
        };
        return AddRecord(state, state.Tx, tx);
    }

    // ================================================================ transactions
    /// <summary>Adds an expense/income (or a transfer when Type = Transfer). Same id twice (even if deleted) → null.</summary>
    public Tx? AddTx(WafraState state, TxInput input)
    {
        if (input.Id is not null && FindAny(state.Tx, input.Id) is not null) return null;
        if (input.Type == TxType.Transfer)
            return AddTransfer(state, new TransferInput
            {
                Id = input.Id, FromWalletId = input.WalletId ?? "", ToWalletId = input.ToWalletId ?? "", Amount = input.Amount,
                Date = input.Date, Note = input.Note, MemberId = input.MemberId,
            });
        CheckTypeCat(state, input.Type, input.CatId);
        var source = input.Source ?? (string.IsNullOrEmpty(input.RecurringId) ? TxSources.Manual : TxSources.Recurring);
        if (!TxSources.All.Contains(source)) throw Fail(ErrorCodes.Type);
        var amount = Amount(state, input.Amount);
        var date = input.Date ?? Today;
        var tx = new Tx
        {
            Id = input.Id ?? Uid(), Type = input.Type, Amount = amount, CatId = input.CatId,
            WalletId = WalletOrDefault(state, input.WalletId), MemberId = MemberOrDefault(state, input.MemberId),
            Note = CleanText(input.Note), Date = date, Created = NowStamp(),
            RecurringId = string.IsNullOrEmpty(input.RecurringId) ? null : input.RecurringId,
            Source = source, CaptureId = string.IsNullOrEmpty(input.CaptureId) ? null : input.CaptureId,
            Occurrence = string.IsNullOrEmpty(input.RecurringId) ? null : input.Occurrence,
        };
        return AddRecord(state, state.Tx, tx);
    }

    /// <summary>Validates the whole patch before changing anything.</summary>
    public Tx UpdateTx(WafraState state, string id, TxPatch patch)
    {
        var tx = Find(state.Tx, id) ?? throw Fail(ErrorCodes.NotFound);
        var type = patch.Type ?? tx.Type;
        if ((type == TxType.Transfer) != (tx.Type == TxType.Transfer)) throw Fail(ErrorCodes.Type);
        var amount = patch.Amount is decimal a ? Amount(state, a) : tx.Amount;
        var date = patch.Date ?? tx.Date;
        var note = patch.Note is not null ? CleanText(patch.Note) : tx.Note;
        var walletId = patch.WalletId ?? tx.WalletId;
        var memberId = patch.MemberId is not null ? MemberOrDefault(state, patch.MemberId) : tx.MemberId;
        if (GetWallet(state, walletId) is null) throw Fail(ErrorCodes.Wallet);
        string? toWallet = tx.ToWalletId, catId = tx.CatId;
        if (type == TxType.Transfer)
        {
            toWallet = patch.ToWalletId ?? tx.ToWalletId;
            if (GetWallet(state, toWallet) is null || toWallet == walletId) throw Fail(ErrorCodes.Wallet);
        }
        else
        {
            catId = patch.CatId ?? tx.CatId;
            CheckTypeCat(state, type, catId);
        }
        tx.Type = type; tx.Amount = amount; tx.Date = date; tx.Note = note; tx.WalletId = walletId; tx.MemberId = memberId;
        tx.ToWalletId = toWallet; tx.CatId = catId;
        Touch(state, tx);
        return tx;
    }

    /// <summary>Soft delete. false when unknown or already deleted.</summary>
    public bool DeleteTx(WafraState state, string id)
    {
        var tx = Find(state.Tx, id);
        if (tx is null) return false;
        SoftDelete(state, tx);
        return true;
    }

    // ================================================================ summaries
    internal static double JsRound(double x) => Math.Floor(x + 0.5);

    /// <summary>Month figures (transfers excluded). Pct = spent/budget×100 (1 dp) or null without budget.</summary>
    public static MonthSummary MonthSummary(WafraState state, DateOnly date)
    {
        var (from, to) = IsoDate.MonthRange(date);
        var c = Cur(state);
        long income = 0, expense = 0, daily = 0, monthly = 0;
        var spentBy = new Dictionary<string, long>();
        var memOrder = new List<string>(); var byMem = new Dictionary<string, long>();
        foreach (var t in Live(state.Tx))
        {
            if (t.Date < from || t.Date > to || t.Type == TxType.Transfer) continue;
            var a = Money.ToMinor(t.Amount, c);
            if (t.Type == TxType.Income) { income += a; continue; }
            expense += a;
            var key = t.CatId ?? "";
            spentBy[key] = spentBy.GetValueOrDefault(key) + a;
            var cat = GetCategory(state, t.CatId);
            if (cat is not null && cat.Kind == CategoryKind.Monthly) monthly += a; else daily += a;
            var mid = string.IsNullOrEmpty(t.MemberId) ? state.Settings.CurrentMemberId : t.MemberId;
            if (!byMem.ContainsKey(mid)) { byMem[mid] = 0; memOrder.Add(mid); }
            byMem[mid] += a;
        }
        long totalBudget = 0;
        var byCat = new List<(string Id, long Spent, long Budget)>();
        foreach (var cat in Live(state.Categories))
        {
            if (cat.Type != TxType.Expense) continue;
            var budget = cat.Archived ? 0 : Money.ToMinor(cat.Budget, c);
            totalBudget += budget;
            var spent = spentBy.GetValueOrDefault(cat.Id);
            if (spent > 0 || budget > 0) byCat.Add((cat.Id, spent, budget));
        }
        var byCategory = byCat.OrderByDescending(x => x.Spent).ThenByDescending(x => x.Budget)
            .Select(x => new CategorySpend(x.Id, Money.FromMinor(x.Spent, c), Money.FromMinor(x.Budget, c),
                x.Budget > 0 ? (decimal)JsRound((double)x.Spent / x.Budget * 1000) / 10m : null))
            .ToList();
        var byMember = memOrder.Select(k => (k, v: byMem[k])).OrderByDescending(x => x.v)
            .Select(x => new MemberSpend(x.k, Money.FromMinor(x.v, c))).ToList();
        return new MonthSummary(from, to, Money.FromMinor(income, c), Money.FromMinor(expense, c), Money.FromMinor(income - expense, c),
            byCategory, Money.FromMinor(totalBudget, c), Money.FromMinor(totalBudget - expense, c),
            new SpentTotal(Money.FromMinor(daily, c)), new SpentTotal(Money.FromMinor(monthly, c)), byMember)
        { IncomeBySource = IncomeBySource(state, date) };
    }

    /// <summary>Safe to spend today (see <see cref="SafeToSpend"/> for the rule).</summary>
    public static decimal SafeToSpendToday(WafraState state, DateOnly date) => SafeToSpend(state, date).Amount;

    /// <summary>Month formula: max(0, (totalBudget − expenseSoFar) / daysLeftInclToday), or (income − expense)/daysLeft without budgets;
    /// floored to the minor unit.</summary>
    internal static decimal MonthSafeToSpend(WafraState state, DateOnly date)
    {
        var (from, to) = IsoDate.MonthRange(date);
        var c = Cur(state);
        var daysLeft = IsoDate.DaysBetween(date, to) + 1;
        long income = 0, expense = 0, budget = 0;
        foreach (var t in Live(state.Tx))
        {
            if (t.Date < from || t.Date > date || t.Type == TxType.Transfer) continue;
            if (t.Type == TxType.Income) income += Money.ToMinor(t.Amount, c); else expense += Money.ToMinor(t.Amount, c);
        }
        foreach (var cat in Live(state.Categories)) if (cat.Type == TxType.Expense && !cat.Archived) budget += Money.ToMinor(cat.Budget, c);
        var pool = budget > 0 ? budget - expense : income - expense;
        return pool <= 0 ? 0 : Money.FromMinor(pool / daysLeft, c);
    }

    /// <summary>Top n {type, catId, amount} in the last 60 days (incl. today) by frequency; ties → most recent.</summary>
    public List<QuickPick> QuickPicks(WafraState state, int n = 6, DateOnly? today = null)
    {
        var t0 = today ?? Today;
        var from = t0.AddDays(-59);
        var map = new Dictionary<(TxType, string, decimal), (QuickPick P, int Count, string Last, int Order)>();
        var order = 0;
        foreach (var t in Live(state.Tx))
        {
            if (t.Type == TxType.Transfer || t.Date < from || t.Date > t0 || GetCategory(state, t.CatId) is null) continue;
            var key = (t.Type, t.CatId!, t.Amount);
            if (!map.TryGetValue(key, out var e)) e = (new QuickPick(t.Type, t.CatId!, t.Amount), 0, "", order++);
            var stamp = t.Date.ToIso() + "|" + (t.Created ?? "");
            e = (e.P, e.Count + 1, string.CompareOrdinal(stamp, e.Last) > 0 ? stamp : e.Last, e.Order);
            map[key] = e;
        }
        return map.Values.OrderBy(e => e.Order)
            .OrderByDescending(e => e.Count).ThenByDescending(e => e.Last, StringComparer.Ordinal)
            .Take(Math.Max(0, n)).Select(e => e.P).ToList();
    }
}

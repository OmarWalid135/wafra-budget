using Wafra.Core;

namespace Wafra.UI.Services;

/// <summary>Read-only lookups used by the screens (mirrors the helpers in app/app.js). Soft-deleted records are never shown.</summary>
public sealed partial class AppState
{
    public static IReadOnlyList<string> Currencies => WafraService.Currencies;
    public static readonly string[] GoalIcons = ["🎯", "💻", "🚗", "🏠", "🕋", "✈️", "💍", "🎓", "🛟", "📱"];
    public static readonly int[] Karats = [24, 21, 18];

    public WafraLimits Limits => WafraService.Limits;

    /// <summary>JS string for an enum value ('ewallet', 'property', 'daily', ...) = the i18n key suffix.</summary>
    public static string Key(Enum e) => e.ToString().ToLowerInvariant();

    public static string WalletIcon(WalletKind kind) => kind switch
    {
        WalletKind.Cash => "💵", WalletKind.Bank => "🏦", WalletKind.Ewallet => "📱", WalletKind.Card => "💳", _ => "👛"
    };

    public static string AssetIcon(AssetKind kind) => kind switch
    {
        AssetKind.Gold => "🪙", AssetKind.Property => "🏠", AssetKind.Vehicle => "🚗", _ => "💎"
    };

    public string Lang => State.Settings.Lang == "en" ? "en" : "ar";
    public string Currency => string.IsNullOrEmpty(State.Settings.Currency) ? "JOD" : State.Settings.Currency;

    public bool IsPro => _ent.IsPro;

    /// <summary>W05: the ledger currency is locked once any monetary data exists (Core decides).</summary>
    public bool CanChangeCurrency => WafraService.CanChangeCurrency(State);

    /// <summary>Evaluates fn; any exception → fallback (render must never crash on one bad record).</summary>
    public T Safe<T>(Func<T> fn, T fallback)
    {
        try { return fn(); }
        catch (Exception) { return fallback; }
    }

    public Category? Cat(string? id) => WafraService.GetCategory(State, id);

    public string CatName(Category? c)
    {
        if (c is null) return _loc["unknown"];
        var n = WafraService.CategoryName(State, c.Id, Lang);
        return string.IsNullOrEmpty(n) ? _loc["unknown"] : n;
    }

    public string CatName(string? id) => CatName(Cat(id));

    public IReadOnlyList<Category> ActiveCats(TxType type) =>
        WafraService.Live(State.Categories).Where(c => c.Type == type && !c.Archived).ToList();

    public IReadOnlyList<Wallet> ActiveWallets => WafraService.ActiveWallets(State).ToList();

    public Wallet? WalletById(string? id) => WafraService.GetWallet(State, id);

    public string WalletName(string? id) => WalletById(id)?.Name ?? _loc["unknown"];

    public string WalletLabel(Wallet w) => (string.IsNullOrEmpty(w.Icon) ? WalletIcon(w.Kind) : w.Icon) + " " + w.Name;

    public IReadOnlyList<Member> Members => WafraService.Live(State.Settings.Members).ToList();

    public string MemberName(string? id) => Members.FirstOrDefault(m => m.Id == id)?.Name ?? "";

    public string? CurrentMemberId =>
        Members.Any(m => m.Id == State.Settings.CurrentMemberId) ? State.Settings.CurrentMemberId : Members.FirstOrDefault()?.Id;

    /// <summary>Last wallet used in Quick Add (remembered for this session), else the first active wallet.</summary>
    public string? LastWalletId { get; set; }

    public string? DefaultWalletId
    {
        get
        {
            var w = WalletById(LastWalletId);
            if (w is not null && !w.Archived) return w.Id;
            return WafraService.ActiveWallets(State).FirstOrDefault()?.Id;
        }
    }

    public string? OtherWallet(string? id) => WafraService.ActiveWallets(State).FirstOrDefault(w => w.Id != id)?.Id;

    public IEnumerable<Tx> MonthTx(DateOnly month)
    {
        var (from, to) = IsoDate.MonthRange(month);
        return WafraService.Live(State.Tx).Where(x => x.Date >= from && x.Date <= to);
    }

    /// <summary>Newest first (date, then created).</summary>
    public static int TxSort(Tx a, Tx b)
    {
        var c = b.Date.CompareTo(a.Date);
        return c != 0 ? c : string.CompareOrdinal(b.Created ?? "", a.Created ?? "");
    }

    /// <summary>Category chips for the keypad: last-used (manual entries) first, then the rest.</summary>
    public IReadOnlyList<Category> OrderedCats(TxType type)
    {
        var cats = ActiveCats(type);
        var seen = new HashSet<string>();
        var outList = new List<Category>();
        var recent = WafraService.Live(State.Tx).Where(x => x.Type == type && string.IsNullOrEmpty(x.RecurringId))
            .OrderByDescending(x => x.Created ?? x.Date.ToIso(), StringComparer.Ordinal);
        foreach (var x in recent)
        {
            if (outList.Count >= cats.Count) break;
            if (x.CatId is null || seen.Contains(x.CatId)) continue;
            var c = cats.FirstOrDefault(k => k.Id == x.CatId);
            if (c is null) continue;
            seen.Add(c.Id);
            outList.Add(c);
        }
        outList.AddRange(cats.Where(c => !seen.Contains(c.Id)));
        return outList;
    }

    public static int DaysInMonth(DateOnly d) => DateTime.DaysInMonth(d.Year, d.Month);

    // ------------------------------------------------------------------ input parsing (throws DomainException)
    /// <summary>Parses a user-typed amount via Core (Arabic digits, ٫, strict decimals). Throws err_amount.</summary>
    public decimal ReadAmount(string? raw, bool allowZero = false)
    {
        var n = WafraService.ParseAmount((raw ?? "").Trim(), Currency);
        if (n < 0 || (n == 0 && !allowZero)) throw new DomainException(ErrorCodes.Amount);
        return n;
    }

    public decimal? ReadOptionalAmount(string? raw) => string.IsNullOrWhiteSpace(raw) ? null : ReadAmount(raw);

    /// <summary>Signed amount (opening balance may be negative); empty = 0.</summary>
    public decimal ReadSigned(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? 0m : Money.ParseSigned(raw, Currency);

    /// <summary>Gold grams (up to 3 decimals, &gt; 0). Throws err_asset.</summary>
    public decimal ReadGrams(string? raw)
    {
        try
        {
            var g = WafraService.ParseAmount((raw ?? "").Trim(), "JOD");
            if (g <= 0) throw new DomainException(ErrorCodes.Asset);
            return g;
        }
        catch (DomainException) { throw new DomainException(ErrorCodes.Asset); }
    }

    // ------------------------------------------------------------------ briefing text
    /// <summary>Formats a Today-briefing item: money for amounts, dates, |days|, joined names.</summary>
    public string BriefText(BriefingItem it)
    {
        var vars = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (k, v) in it.Params)
        {
            vars[k] = v switch
            {
                decimal d when k is "pct" or "percent" => (int)Math.Round(d),
                string code when k == "reason" => _loc.Has(code) ? _loc[code] : _loc["err_generic"],
                decimal d => _loc.Money(d),
                int i when k == "days" => Math.Abs(i),
                DateOnly dt => _loc.DateShort(dt),
                IEnumerable<string> names => _loc.JoinList(names),
                _ => v,
            };
        }
        return _loc.T(it.TitleKey, vars);
    }
}

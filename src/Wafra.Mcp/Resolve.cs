using System.Globalization;
using System.Text;
using Wafra.Core;

namespace Wafra.Mcp;

/// <summary>Turns the loose text an assistant sends (amounts, names, dates) into Wafra ids/values.</summary>
public static class Resolve
{
    // ------------------------------------------------------------------ amounts

    /// <summary>
    /// Positive amount in the ledger currency from "3.5", "٣٫٥", "1,250", "3.5 JOD", "٣٫٥ دينار" or an expression "2.5+1.25"
    /// (WafraService.ParseAmount, else WafraService.EvalExpr). Rounded to the currency (JOD 3 decimals). ≤ 0 → err_amount.
    /// </summary>
    public static decimal Amount(WafraState s, string? text, bool allowNegative = false)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ToolError("amount is required (e.g. \"3.5\", \"٣٫٥\" or \"2.5+1.25\").");
        var cur = WafraService.Cur(s);
        var cleaned = StripUnits(text);
        var negative = false;
        if (allowNegative && cleaned.Length > 0 && cleaned[0] is '-' or '−')
        {
            negative = true;
            cleaned = cleaned[1..];
        }
        decimal value;
        try { value = WafraService.ParseAmount(cleaned, cur); }
        catch (DomainException)
        {
            if (!cleaned.Any(c => c is '+' or '-' or '−' or '–' or '*' or '×' or '/' or '÷' or '(' or ')'))
                throw new DomainException(ErrorCodes.Amount);
            value = WafraService.ParseAmount(WafraService.EvalExpr(cleaned), cur);
        }
        if (value <= 0) throw new DomainException(ErrorCodes.Amount);
        return negative ? -value : value;
    }

    /// <summary>Removes currency words/symbols and letters ("JOD", "دينار", "JD", "$") but keeps digits and operators.</summary>
    internal static string StripUnits(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Trim())
        {
            var cat = char.GetUnicodeCategory(c);
            if (char.IsLetter(c) || cat == UnicodeCategory.CurrencySymbol || cat == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(c);
        }
        return Money.NormalizeDigits(sb.ToString());
    }

    // ------------------------------------------------------------------ dates

    /// <summary>"yyyy-MM-dd" (Latin or Arabic digits), "today"/"اليوم", "yesterday"/"أمس"; null/blank → default.</summary>
    public static DateOnly? Date(string? text, DateOnly today, DateOnly? fallback = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        var t = Norm(text);
        if (t is "today" or "اليوم" or "now") return today;
        if (t is "yesterday" or "امس" or "البارحه") return today.AddDays(-1);
        if (t is "tomorrow" or "بكره" or "غدا") return today.AddDays(1);
        var d = Money.NormalizeDigits(text.Trim()).Replace('/', '-');
        if (IsoDate.TryParse(d, out var iso)) return iso;
        throw new ToolError($"Invalid date \"{text}\". Use yyyy-MM-dd (e.g. {today.ToIso()}), or \"today\" / \"yesterday\".");
    }

    /// <summary>A month: "yyyy-MM", "yyyy-MM-dd", "this"/"current", "last"/"previous"; blank → current month. Returns the 1st.</summary>
    public static DateOnly Month(string? text, DateOnly today)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        if (string.IsNullOrWhiteSpace(text)) return first;
        var t = Norm(text);
        if (t is "this" or "current" or "this month" or "هالشهر" or "هذا الشهر" or "الشهر الحالي") return first;
        if (t is "last" or "previous" or "last month" or "الشهر الماضي" or "الشهر اللي فات") return first.AddMonths(-1);
        var d = Money.NormalizeDigits(text.Trim()).Replace('/', '-');
        if (d.Length == 7 && DateOnly.TryParseExact(d + "-01", IsoDate.Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)) return m;
        if (IsoDate.TryParse(d, out var full)) return new DateOnly(full.Year, full.Month, 1);
        throw new ToolError($"Invalid month \"{text}\". Use yyyy-MM (e.g. {today:yyyy-MM}).");
    }

    // ------------------------------------------------------------------ text normalization

    /// <summary>Lower-case, Arabic letters unified (أإآ→ا, ة→ه, ى→ي), diacritics/tatweel removed, spaces collapsed.</summary>
    public static string Norm(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new StringBuilder(s.Length);
        var space = false;
        foreach (var ch in s.Trim().ToLowerInvariant())
        {
            var c = ch switch { 'أ' or 'إ' or 'آ' or 'ٱ' => 'ا', 'ة' => 'ه', 'ى' => 'ي', 'ؤ' => 'و', 'ئ' => 'ي', _ => ch };
            if (c is >= 'ً' and <= 'ْ' || c == 'ـ' || c == 'ٰ') continue;
            if (char.IsWhiteSpace(c) || c is '_' or '-') { space = true; continue; }
            if (space && sb.Length > 0) sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Norm without a leading Arabic definite article ("القهوه" → "قهوه").</summary>
    private static string NormBare(string? s)
    {
        var n = Norm(s);
        return n.StartsWith("ال", StringComparison.Ordinal) && n.Length > 3 ? n[2..] : n;
    }

    internal static int Levenshtein(string a, string b)
    {
        var d = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) d[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            var prev = d[0]; d[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var tmp = d[j];
                d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = tmp;
            }
        }
        return d[b.Length];
    }

    /// <summary>
    /// Generic fuzzy pick: exact id → exact name → synonym → contains → edit distance. One stage with exactly one hit wins;
    /// several hits in the first matching stage = ambiguous (ToolError listing them); none = ToolError listing the options.
    /// </summary>
    private static T Pick<T>(string what, string query, IReadOnlyList<T> items, Func<T, string> id, Func<T, IEnumerable<string>> names,
        Func<T, string> label, string listTool, Func<string, string?>? synonym = null)
    {
        var q = query.Trim();
        var byId = items.Where(x => string.Equals(id(x), q, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byId.Count == 1) return byId[0];
        var nq = NormBare(q);
        if (nq.Length == 0) throw new ToolError($"{what} is required. Call {listTool}.");
        List<T> Stage(Func<T, bool> f) => items.Where(f).ToList();
        var stages = new List<Func<List<T>>>
        {
            () => Stage(x => names(x).Any(n => NormBare(n) == nq)),
            () => synonym?.Invoke(nq) is string sid ? Stage(x => id(x) == sid) : new List<T>(),
            () => nq.Length >= 3 ? Stage(x => names(x).Any(n => { var nn = NormBare(n); return nn.Length >= 3 && (nn.Contains(nq) || nq.Contains(nn)); })) : new List<T>(),
            () => Stage(x => names(x).Any(n => { var nn = NormBare(n); return nn.Length >= 4 && Levenshtein(nn, nq) <= (nq.Length <= 5 ? 1 : 2); })),
        };
        foreach (var stage in stages)
        {
            var hits = stage();
            if (hits.Count == 1) return hits[0];
            if (hits.Count > 1)
                throw new ToolError($"\"{query}\" matches several {what}s: {string.Join("; ", hits.Select(label))}. Use the exact id.");
        }
        throw new ToolError($"Unknown {what} \"{query}\". Options: {string.Join("; ", items.Select(label))}. (See {listTool}.)");
    }

    // ------------------------------------------------------------------ categories

    /// <summary>Common words (normalized) → default category ids, so "taxi", "بنزين" or "شاورما" land in the right place.</summary>
    private static readonly Dictionary<string, string> CategorySynonyms = BuildSynonyms(new()
    {
        ["cat_food"] = new[] { "food", "restaurant", "lunch", "dinner", "breakfast", "meal", "eating out", "اكل", "أكل", "طعام", "مطعم", "غدا", "غداء", "عشا", "عشاء", "فطور", "اكل برا" },
        ["cat_fastfood"] = new[] { "fast food", "fastfood", "burger", "pizza", "shawarma", "falafel", "delivery", "talabat", "شاورما", "برغر", "بيتزا", "فلافل", "وجبه سريعه", "وجبات", "طلبات", "دليفري" },
        ["cat_coffee"] = new[] { "coffee", "cafe", "café", "tea", "starbucks", "latte", "قهوه", "كافيه", "كوفي", "شاي", "نسكافيه" },
        ["cat_groceries"] = new[] { "groceries", "grocery", "supermarket", "market", "carrefour", "vegetables", "بقاله", "سوبرماركت", "سوبر ماركت", "خضار", "مول", "كارفور", "تموين", "مقاضي" },
        ["cat_transport"] = new[] { "transport", "taxi", "uber", "careem", "bus", "fuel", "gas", "petrol", "parking", "car", "مواصلات", "تكسي", "تاكسي", "اوبر", "كريم", "باص", "بنزين", "وقود", "سرفيس", "مواقف", "سياره" },
        ["cat_bills"] = new[] { "bills", "bill", "electricity", "water", "internet", "phone", "mobile", "utilities", "فواتير", "فاتوره", "كهربا", "كهرباء", "مي", "مياه", "ميه", "انترنت", "نت", "تلفون", "موبايل", "خط" },
        ["cat_rent"] = new[] { "rent", "housing", "ايجار", "اجار", "إيجار", "سكن", "اجره البيت" },
        ["cat_loan"] = new[] { "loan", "installment", "instalment", "قرض", "قسط", "اقساط", "قسط القرض" },
        ["cat_subs"] = new[] { "subscriptions", "subscription", "netflix", "spotify", "shahid", "gym", "اشتراك", "اشتراكات", "نتفلكس", "شاهد", "جيم", "نادي" },
        ["cat_shopping"] = new[] { "shopping", "clothes", "shoes", "amazon", "تسوق", "ملابس", "اواعي", "احذيه", "شوز", "تسوّق" },
        ["cat_health"] = new[] { "health", "pharmacy", "medicine", "doctor", "hospital", "clinic", "dentist", "صحه", "صيدليه", "دوا", "دواء", "دكتور", "طبيب", "مستشفى", "عياده", "اسنان" },
        ["cat_family"] = new[] { "family", "kids", "children", "school", "baby", "عائله", "العيله", "عيله", "اولاد", "اطفال", "مدرسه", "بيبي", "حفاضات" },
        ["cat_entertainment"] = new[] { "entertainment", "fun", "cinema", "movie", "games", "outing", "trip", "ترفيه", "سينما", "العاب", "طلعه", "رحله", "سهره" },
        ["cat_other"] = new[] { "other", "misc", "miscellaneous", "اخرى", "أخرى", "متفرقات", "غيره" },
        ["cat_salary"] = new[] { "salary", "paycheck", "wage", "payroll", "راتب", "الراتب", "معاش", "رواتب" },
        ["cat_side"] = new[] { "side income", "freelance", "bonus", "side", "commission", "دخل اضافي", "شغل حر", "فريلانس", "مكافاه", "عموله", "اضافي" },
        ["cat_gift"] = new[] { "gift", "eidiyah", "eidieh", "present", "هديه", "عيديه", "هدايا" },
    });

    private static Dictionary<string, string> BuildSynonyms(Dictionary<string, string[]> src)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, words) in src)
            foreach (var w in words) { d.TryAdd(NormBare(w), id); d.TryAdd(Norm(w), id); }
        return d;
    }

    public static string CategoryLabel(Category c) => $"{c.Id} ({c.Name?.En} / {c.Name?.Ar})";

    /// <summary>
    /// Category by id ("cat_food"), bare key ("food"), EN/AR name ("Coffee", "قهوة"), common synonym ("taxi", "بنزين") or a close
    /// spelling. type = Expense/Income restricts the search (null = any). Archived categories are used only if nothing else matches.
    /// </summary>
    public static Category Category(WafraState s, string? query, TxType? type)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new ToolError("category is required. Call list_categories.");
        var all = WafraService.Live(s.Categories).Where(c => type is null || c.Type == type).ToList();
        var q = query.Trim();
        var key = all.FirstOrDefault(c => string.Equals(c.Id, "cat_" + q, StringComparison.OrdinalIgnoreCase));
        if (key is not null) return key;
        var active = all.Where(c => !c.Archived).ToList();
        string? Syn(string n) => CategorySynonyms.TryGetValue(n, out var id) && all.Any(c => c.Id == id) ? id : null;
        try
        {
            return Pick("category", q, active, c => c.Id, c => new[] { c.Name?.En ?? "", c.Name?.Ar ?? "" }, CategoryLabel, "list_categories", Syn);
        }
        catch (ToolError) when (all.Count > active.Count)
        {
            return Pick("category", q, all, c => c.Id, c => new[] { c.Name?.En ?? "", c.Name?.Ar ?? "" }, CategoryLabel, "list_categories", Syn);
        }
    }

    // ------------------------------------------------------------------ wallets / members / goals / debts

    private static readonly Dictionary<string, WalletKind> WalletKindWords = new(StringComparer.Ordinal)
    {
        ["cash"] = WalletKind.Cash, ["كاش"] = WalletKind.Cash, ["نقد"] = WalletKind.Cash, ["نقدي"] = WalletKind.Cash, ["نقدا"] = WalletKind.Cash, ["كيس"] = WalletKind.Cash,
        ["bank"] = WalletKind.Bank, ["بنك"] = WalletKind.Bank, ["حساب"] = WalletKind.Bank,
        ["ewallet"] = WalletKind.Ewallet, ["e wallet"] = WalletKind.Ewallet, ["wallet"] = WalletKind.Ewallet, ["cliq"] = WalletKind.Ewallet, ["محفظه"] = WalletKind.Ewallet, ["كليك"] = WalletKind.Ewallet,
        ["card"] = WalletKind.Card, ["credit card"] = WalletKind.Card, ["visa"] = WalletKind.Card, ["بطاقه"] = WalletKind.Card, ["فيزا"] = WalletKind.Card,
    };

    public static string WalletLabel(Wallet w) => $"{w.Id} ({w.Name}, {w.Kind.ToString().ToLowerInvariant()})";

    /// <summary>Wallet by id, name ("Arab Bank", "نقدي") or kind word ("cash", "كاش", "bank") when exactly one active wallet has that kind.</summary>
    public static Wallet Wallet(WafraState s, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new ToolError("wallet is required. Call list_wallets.");
        var active = WafraService.ActiveWallets(s).ToList();
        var nq = NormBare(query);
        if (!active.Any(w => string.Equals(w.Id, query.Trim(), StringComparison.OrdinalIgnoreCase) || NormBare(w.Name) == nq)
            && WalletKindWords.TryGetValue(nq, out var kind))
        {
            var ofKind = active.Where(w => w.Kind == kind).ToList();
            if (ofKind.Count == 1) return ofKind[0];
        }
        return Pick("wallet", query, active, w => w.Id, w => new[] { w.Name }, WalletLabel, "list_wallets");
    }

    /// <summary>W41: the wallet a posting will really use: the named one, else WafraService's default (first live non-archived wallet,
    /// else the first live wallet). Used for BOTH the fingerprint and the posting.</summary>
    public static string EffectiveWallet(WafraState s, string? query)
    {
        if (!string.IsNullOrWhiteSpace(query)) return Wallet(s, query).Id;
        var w = WafraService.Live(s.Wallets).FirstOrDefault(x => !x.Archived) ?? WafraService.Live(s.Wallets).FirstOrDefault();
        return w?.Id ?? throw new DomainException(ErrorCodes.Wallet);
    }

    /// <summary>W41: the member a posting will really use: the named one, else Settings.CurrentMemberId.</summary>
    public static string EffectiveMember(WafraState s, string? query) =>
        string.IsNullOrWhiteSpace(query) ? s.Settings.CurrentMemberId : Member(s, query).Id;

    public static Member Member(WafraState s, string? query)
    {
        var members = WafraService.Live(s.Settings.Members).ToList();
        var nq = Norm(query);
        if (nq is "me" or "انا" or "i" or "myself")
            return WafraService.Find(s.Settings.Members, s.Settings.CurrentMemberId) ?? members.First();
        return Pick("member", query ?? "", members, m => m.Id, m => new[] { m.Name }, m => $"{m.Id} ({m.Name})", "list_wallets (members)");
    }

    public static Goal Goal(WafraState s, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new ToolError("goal is required. Call list_goals.");
        var goals = WafraService.ActiveGoals(s).ToList();
        return Pick("goal", query, goals, g => g.Id, g => new[] { g.Name }, g => $"{g.Id} ({g.Name})", "list_goals");
    }

    /// <summary>Open debt by id or person name (several open debts with that person = ambiguous).</summary>
    public static Debt Debt(WafraState s, string? query, bool includeClosed = false)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new ToolError("debt is required (id or person name). Call list_debts.");
        var open = (includeClosed ? WafraService.Live(s.Debts) : WafraService.OpenDebts(s)).ToList();
        return Pick("debt", query, open, d => d.Id, d => new[] { d.Person },
            d => $"{d.Id} ({d.Person}, {(d.Direction == DebtDirection.Lent ? "owes me" : "I owe")} {WafraService.DebtOutstanding(s, d.Id)})", "list_debts");
    }

    /// <summary>"lent" (they owe me) or "borrowed" (I owe them), with friendly AR/EN aliases.</summary>
    public static DebtDirection Direction(string? text)
    {
        var t = Norm(text);
        return t switch
        {
            "lent" or "lend" or "owed to me" or "owedtome" or "they owe me" or "receivable" or "اقرضت" or "سلفت" or "لي" or "الي" or "مديون لي"
                => DebtDirection.Lent,
            "borrowed" or "borrow" or "i owe" or "iowe" or "payable" or "استلفت" or "اقترضت" or "تسلفت" or "علي" or "انا مديون"
                => DebtDirection.Borrowed,
            _ => throw new ToolError("direction must be \"lent\" (they owe me / سلّفت) or \"borrowed\" (I owe them / استلفت)."),
        };
    }
}

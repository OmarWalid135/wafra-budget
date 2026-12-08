using Wafra.Core;

namespace Wafra.Core.Tests;

public abstract class TestBase
{
    protected static readonly DateOnly T = new(2026, 12, 8);
    protected readonly FixedClock Clock = new(T);
    protected readonly WafraService Core;
    protected TestBase() { Core = new WafraService(Clock); }

    protected static DateOnly D(string iso) => IsoDate.Parse(iso);
    protected static WafraState Fresh(string lang = "en") => WafraService.DefaultState(lang);
    protected static readonly string ProCode = WafraService.MakeProCode("TEST");
    protected static WafraState Pro(WafraState s) { WafraService.ActivatePro(s, ProCode); return s; }
    protected static void Throws(string code, Action a)
    {
        var e = Assert.Throws<DomainException>(a);
        Assert.Equal(code, e.Code);
    }
    protected static void Throws(string code, Func<object?> f) => Throws(code, () => { f(); });
    protected static string Snap(WafraState s) => WafraJson.SerializeState(s);

    protected Tx Exp(WafraState s, string cat, decimal amount, string date, string? wallet = null, string? member = null, string? note = null) =>
        Core.AddTx(s, new TxInput { Type = TxType.Expense, CatId = cat, Amount = amount, Date = D(date), WalletId = wallet, MemberId = member, Note = note })!;
    protected Tx Inc(WafraState s, string cat, decimal amount, string date, string? wallet = null) =>
        Core.AddTx(s, new TxInput { Type = TxType.Income, CatId = cat, Amount = amount, Date = D(date), WalletId = wallet })!;
}

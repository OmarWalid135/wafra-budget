using System.Security.Cryptography;
using Wafra.Core;

namespace Wafra.Core.Tests;

public abstract class TestBase
{
    protected static readonly DateOnly T = new(2026, 12, 8);
    protected readonly FixedClock Clock = new(T);
    protected readonly WafraService Core;
    /// <summary>Ephemeral test signing key (the real private key never exists in the repo).</summary>
    protected static readonly ECDsa TestKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    protected static readonly string TestPublicKey = Convert.ToBase64String(TestKey.ExportSubjectPublicKeyInfo());
    protected static readonly IEntitlementVerifier TestVerifier = new EcdsaEntitlementVerifier(TestPublicKey);
    protected TestBase() { Core = new WafraService(Clock, TestVerifier); }

    /// <summary>What tools/WafraProIssuer does, with the test key.</summary>
    protected static string IssueCode(string id, ECDsa? key = null)
    {
        var payload = ProCode.BuildPayload(id, T);
        return ProCode.Format(payload, (key ?? TestKey).SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    protected static DateOnly D(string iso) => IsoDate.Parse(iso);
    protected static WafraState Fresh(string lang = "en") => WafraService.DefaultState(lang);
    protected static readonly string TestProCode = IssueCode("TEST");
    protected WafraState Pro(WafraState s) { Core.ActivateProAsync(s, TestProCode).GetAwaiter().GetResult(); return s; }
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

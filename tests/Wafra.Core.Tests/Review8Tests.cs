using System.Globalization;
using Wafra.Core;

namespace Wafra.Core.Tests;

/// <summary>Regression tests for ChatGPT review #8 (docs/CODE-REVIEW.md): ContentHash must be identical on every device.</summary>
public sealed class Review8Tests : TestBase
{
    private static Tx Sample(decimal amount = 3.50m) => new()
    {
        Id = "rec_r1_2026-12-09",
        Type = TxType.Income,
        Amount = amount,
        CatId = "cat_freelance",
        WalletId = "w_bank",
        MemberId = "m_me",
        Note = "دفعة \"تصميم\" <logo> & co\\ 💚\n",
        Date = new DateOnly(2026, 12, 10),
        Occurrence = new DateOnly(2026, 12, 9),
        RecurringId = "r1",
        Source = TxSources.Manual,
        UpdatedAt = new DateTimeOffset(2026, 12, 9, 10, 0, 1, TimeSpan.Zero),
        DeviceId = "reconcile",
    };

    // The literal values below are the cross-platform contract: any change here makes old and new builds pick different
    // winners for equal-version conflicts (W45). Do not update them without a migration plan.
    private const string PinnedCanonical =
        "{\"amount\":3.5,\"catId\":\"cat_freelance\",\"date\":\"2026-12-10\",\"deleted\":false,\"id\":\"rec_r1_2026-12-09\",\"memberId\":\"m_me\","
        + "\"note\":\"دفعة \\\"تصميم\\\" <logo> & co\\\\ 💚\\u000a\",\"occurrence\":\"2026-12-09\",\"recurringId\":\"r1\","
        + "\"source\":\"manual\",\"type\":\"income\",\"walletId\":\"w_bank\"}";
    private const string PinnedHash = "333d84236c59aa6f5b5f1a6bc5a82ad9628623562ce6ef6624684c1eec90b9a7"; // W54 re-pin; also computed independently with Node crypto

    [Fact]
    public void ContentHash_IsPinnedToALiteralValue()
    {
        Assert.Equal(PinnedCanonical, WafraService.ContentCanonicalJson(Sample()));
        Assert.Equal(PinnedHash, WafraService.ContentHash(Sample()));
        // W56: this pinned canonical text and hash belong to hash schema 2. Any change to ContentCanonicalJson must bump
        // WafraService.HashSchemaVersion (household merge then refuses files of the old schema) AND re-pin both literals here.
        Assert.Equal(2, WafraService.HashSchemaVersion);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("ar-JO")]
    [InlineData("de-DE")]   // ',' decimal separator
    [InlineData("fr-FR")]   // narrow no-break space group separator
    [InlineData("tr-TR")]   // dotless-i casing
    [InlineData("")]        // invariant
    public void ContentHash_DoesNotDependOnCulture(string culture)
    {
        var (c, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            Assert.Equal(PinnedHash, WafraService.ContentHash(Sample()));
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (c, ui); }
    }

    [Fact]
    public void ContentHash_IgnoresDecimalScaleVersionFieldsAndDefaults()
    {
        // the same amount with any scale (3.5 / 3.50 / 3.500, e.g. after arithmetic or a JSON round trip) hashes the same
        foreach (var a in new[] { 3.5m, 3.50m, 3.500m, 7m / 2m, decimal.Parse("3.5000", CultureInfo.InvariantCulture) })
            Assert.Equal(PinnedHash, WafraService.ContentHash(Sample(a)));
        Assert.NotEqual(PinnedHash, WafraService.ContentHash(Sample(3.51m)));

        // version fields are not content: the hash only breaks ties where they are equal
        var other = Sample(); other.UpdatedAt = other.UpdatedAt.ToOffset(TimeSpan.FromHours(3)).AddTicks(1); other.DeviceId = "dev-x";
        Assert.Equal(PinnedHash, WafraService.ContentHash(other));

        // W54: only null/absent is omitted; explicit null equals absent, but "" (and 0/false) is content
        var d = Sample(); d.ToWalletId = null; d.CaptureId = null; d.Created = null;
        Assert.Equal(PinnedHash, WafraService.ContentHash(d));
        var empty = Sample(); empty.Created = "";
        Assert.NotEqual(PinnedHash, WafraService.ContentHash(empty));
        var tomb = Sample(); tomb.Deleted = true;
        Assert.NotEqual(PinnedHash, WafraService.ContentHash(tomb));

        // a JSON round trip (export → import on another device) keeps the hash
        var s = Fresh(); s.Tx.Add(Sample());
        var back = WafraJson.DeserializeState(Snap(s))!.Tx.Single(t => t.Id == Sample().Id);
        Assert.Equal(PinnedHash, WafraService.ContentHash(back));
    }

    [Fact]
    public void Restore_EqualStampAlwaysTakesTheBackupCopy_HouseholdUsesTheContentHash()
    {
        // unversioned records (JS prototype: MinValue, ""): restore must take the backup's content whatever the hash order;
        // household merge picks the same winner on both sides (higher ContentHash)
        foreach (var opening in new[] { 1m, 2m, 3m, 5m, 8m, 13m, 1350m })
        {
            var backup = Fresh("en");
            var w = backup.Wallets.Single(x => x.Id == "w_bank");
            w.OpeningBalance = opening; w.UpdatedAt = DateTimeOffset.MinValue; w.DeviceId = "";
            var file = Core.ExportJson(backup);

            var local = Fresh("en");
            var mine = local.Wallets.Single(x => x.Id == "w_bank");
            mine.UpdatedAt = DateTimeOffset.MinValue; mine.DeviceId = "";
            var a = WafraJson.DeserializeState(Snap(local))!;  // same unversioned local copy, for the household half
            Core.ImportJson(local, file);
            Assert.Equal(opening, local.Wallets.Single(x => x.Id == "w_bank").OpeningBalance);

            var b = WafraJson.DeserializeState(Snap(backup))!;
            var fileA = Core.ExportJson(a); var fileB = Core.ExportJson(b);
            Core.MergeHousehold(a, fileB); Core.MergeHousehold(b, fileA);
            Assert.Equal(a.Wallets.Single(x => x.Id == "w_bank").OpeningBalance, b.Wallets.Single(x => x.Id == "w_bank").OpeningBalance);
        }
    }
}

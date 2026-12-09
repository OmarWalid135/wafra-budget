using System.Text.Json;
using Wafra.Core;

namespace Wafra.Core.Tests;

/// <summary>Regression tests for ChatGPT review #9 (docs/CODE-REVIEW.md, W54): ContentHash meaning collisions and schema pin.</summary>
public sealed class Review9Tests : TestBase
{
    // ================================================================ W54: null vs 0 must not collide
    [Fact]
    public void W54_RemainingCountNullVsZero_HashDifferently_AndHouseholdsConvergeBothWays()
    {
        var x = Fresh();
        var rule = Core.AddRecurring(x, new RecurringInput { Type = TxType.Expense, CatId = "cat_bills", Amount = 30, Freq = RecurrenceFreq.Monthly, Day = 20,
            StartDate = D("2026-12-01"), WalletId = "w_bank", RemainingCount = 3 }, D("2026-12-01"));
        var stamp = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

        WafraState Device(string device, int? remaining)
        {
            var d = WafraService.Migrate(WafraJson.DeserializeState(Snap(x))!);
            d.Settings.DeviceId = device;
            var r = d.Recurring.Single(r => r.Id == rule.Id);
            r.RemainingCount = remaining; r.Active = true; r.UpdatedAt = stamp; r.DeviceId = "dev-shared"; // equal stamps
            return d;
        }
        var a = Device("dev-a", null);   // repeat forever
        var b = Device("dev-b", 0);      // stop
        var ra = a.Recurring.Single(r => r.Id == rule.Id); var rb = b.Recurring.Single(r => r.Id == rule.Id);
        Assert.Equal(WafraService.EntityVersion(ra), WafraService.EntityVersion(rb));
        Assert.NotEqual(WafraService.ContentHash(ra), WafraService.ContentHash(rb));
        Assert.NotEqual(0, WafraService.CompareVersion(ra, rb));
        Assert.Equal(-WafraService.CompareVersion(ra, rb), WafraService.CompareVersion(rb, ra));
        int? expected = WafraService.CompareVersion(ra, rb) > 0 ? null : 0;

        var coreB = new WafraService(Clock);
        var fileA = Core.ExportJson(a); var fileB = coreB.ExportJson(b);
        Core.MergeHousehold(a, fileB);
        coreB.MergeHousehold(b, fileA);
        var fa = a.Recurring.Single(r => r.Id == rule.Id); var fb = b.Recurring.Single(r => r.Id == rule.Id);
        Assert.Equal((expected, fa.Active, fa.NextDate), (fb.RemainingCount, fb.Active, fb.NextDate));
        Assert.Equal(expected, fa.RemainingCount);
        Assert.Equal(WafraService.ContentHash(fa), WafraService.ContentHash(fb));

        // a further exchange is a no-op
        var sa = Snap(a); var sb = Snap(b);
        Core.MergeHousehold(a, coreB.ExportJson(b)); coreB.MergeHousehold(b, Core.ExportJson(a));
        Assert.Equal((sa, sb), (Snap(a), Snap(b)));

        // at the next due date both households do the same thing (both post the bill, or neither does) ...
        var pa = Core.PostDueRecurring(a, D("2026-12-21")).Count; var pb = coreB.PostDueRecurring(b, D("2026-12-21")).Count;
        Assert.Equal(pa, pb);
        Assert.Equal(WafraService.WalletBalance(a, "w_bank"), WafraService.WalletBalance(b, "w_bank"));
        // ... and stay converged after the next exchange
        fileA = Core.ExportJson(a); fileB = coreB.ExportJson(b);
        Core.MergeHousehold(a, fileB); coreB.MergeHousehold(b, fileA);
        fa = a.Recurring.Single(r => r.Id == rule.Id); fb = b.Recurring.Single(r => r.Id == rule.Id);
        Assert.Equal((fa.RemainingCount, fa.Active, fa.NextDate), (fb.RemainingCount, fb.Active, fb.NextDate));
        Assert.Equal(WafraService.WalletBalance(a, "w_bank"), WafraService.WalletBalance(b, "w_bank"));
        Assert.Equal(WafraService.Live(a.Tx).Count(t => t.RecurringId == rule.Id), WafraService.Live(b.Tx).Count(t => t.RecurringId == rule.Id));
    }

    [Fact]
    public void W54_NullAndTypeDefaultNeverCanonicalizeTheSame()
    {
        // every nullable property whose null and default mean different things (audit in docs/CODE-REVIEW.md, Review 9)
        void Differs<T>(Func<T> make, Action<T> asNull, Action<T> asDefault) where T : SyncEntity
        {
            var n = make(); asNull(n); var z = make(); asDefault(z);
            Assert.NotEqual(WafraService.ContentHash(n), WafraService.ContentHash(z));
        }
        Differs(() => new Recurring { Id = "r" }, r => r.RemainingCount = null, r => r.RemainingCount = 0);
        Differs(() => new Recurring { Id = "r" }, r => r.Type = null, r => r.Type = TxType.Expense);
        Differs(() => new Recurring { Id = "r" }, r => r.PausedReason = null, r => r.PausedReason = "");
        Differs(() => new PendingCapture { Id = "p" }, p => p.Balance = null, p => p.Balance = 0m);
        Differs(() => new Asset { Id = "a" }, a => a.PurchaseValue = null, a => a.PurchaseValue = 0m);
        Differs(() => new Asset { Id = "a" }, a => a.Value = null, a => a.Value = 0m);
        Differs(() => new Asset { Id = "a" }, a => a.Grams = null, a => a.Grams = 0m);
        Differs(() => new Asset { Id = "a" }, a => a.Karat = null, a => a.Karat = 0);
        Differs(() => new Goal { Id = "g" }, g => g.AutoMonthly = null, g => g.AutoMonthly = 0m);
        Differs(() => new Category { Id = "c" }, c => c.Kind = null, c => c.Kind = default(CategoryKind));
        Differs(() => new Category { Id = "c" }, c => c.Budget = 0m, c => c.Budget = 0.01m);
        Differs(() => new Wallet { Id = "w" }, w => w.Archived = false, w => w.Archived = true);
        Differs(() => new Tx { Id = "t" }, t => t.CatId = null, t => t.CatId = "");

        // and a value a reader replaces by its initializer hashes like that initializer on both devices (Note null → "")
        var t1 = new Tx { Id = "t", Note = null }; var t2 = new Tx { Id = "t", Note = "" };
        Assert.Equal(WafraService.ContentHash(t2), WafraService.ContentHash(t1));
        var l1 = new Loan { Id = "l", CatId = null }; var l2 = new Loan { Id = "l", CatId = "cat_loan" };
        Assert.Equal(WafraService.ContentHash(l2), WafraService.ContentHash(l1));
    }

    // ================================================================ hash schema v1
    /// <summary>
    /// The JSON properties of every entity type at hash schema v1. A property added later must be absent from the JSON of a
    /// freshly constructed record (nullable with a null default, or [JsonIgnore(WhenWritingDefault)]); otherwise every
    /// existing record would hash differently on old and new builds and equal-version conflicts would stop converging.
    /// Removing or renaming a v1 property changes hashes too and is refused here. Change this list only consciously.
    /// </summary>
    private static readonly Dictionary<string, string[]> V1 = new()
    {
        ["Member"] = new[] { "name" },
        ["Category"] = new[] { "type", "name", "icon", "budget", "kind", "archived" },
        ["Wallet"] = new[] { "name", "kind", "openingBalance", "icon", "archived" },
        ["Tx"] = new[] { "type", "amount", "catId", "walletId", "toWalletId", "memberId", "note", "date", "created", "recurringId", "source", "captureId", "occurrence" },
        ["SmsSender"] = new[] { "senderId", "displayName", "walletId", "enabled" },
        ["PendingCapture"] = new[] { "fingerprint", "sender", "senderRef", "walletId", "amount", "currency", "direction", "merchant", "cardLast4", "balance",
            "occurredAt", "status", "origin", "reference", "suggestedCatId", "ruleId", "txId" },
        ["CaptureRule"] = new[] { "sender", "merchantPattern", "match", "catId", "walletId", "memberId", "mode" },
        ["Recurring"] = new[] { "kind", "type", "amount", "catId", "note", "freq", "day", "walletId", "memberId", "nextDate", "remainingCount", "active",
            "goalId", "loanId", "anchor", "startsOn", "variable", "pausedReason" },
        ["Goal"] = new[] { "name", "icon", "target", "deadline", "created", "archived", "walletId", "autoMonthly" },
        ["GoalTx"] = new[] { "goalId", "amount", "date", "note", "walletId", "recurringId", "created" },
        ["Debt"] = new[] { "person", "phone", "direction", "amount", "date", "dueDate", "note", "walletId", "closed" },
        ["DebtPayment"] = new[] { "debtId", "amount", "date", "walletId" },
        ["Loan"] = new[] { "name", "lender", "monthlyPayment", "totalMonths", "startDate", "walletId", "catId", "recurringId" },
        ["Asset"] = new[] { "kind", "name", "grams", "karat", "value", "purchaseValue", "date", "note" },
    };
    private static readonly string[] Base = { "id", "updatedAt", "deviceId", "deleted" };

    [Fact]
    public void HashSchemaV1_PropertyListIsPinned()
    {
        var types = typeof(SyncEntity).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(SyncEntity)) && !t.IsAbstract).ToList();
        Assert.Equal(V1.Keys.OrderBy(k => k), types.Select(t => t.Name).Where(V1.ContainsKey).OrderBy(k => k)); // no v1 type removed
        foreach (var t in types)
        {
            var props = WafraJson.Options.GetTypeInfo(t).Properties.Select(p => p.Name).ToList();
            var pinned = V1.TryGetValue(t.Name, out var v) ? Base.Concat(v).ToList() : Base.ToList(); // a new type: base fields pinned
            Assert.True(pinned.All(props.Contains), $"{t.Name}: a hash-schema-v1 property was removed or renamed: {string.Join(", ", pinned.Except(props))}");
            var added = props.Except(pinned).ToList();
            if (added.Count == 0) continue;
            using var fresh = JsonDocument.Parse(JsonSerializer.Serialize(Activator.CreateInstance(t), t, WafraJson.Options));
            foreach (var name in added)
                Assert.False(fresh.RootElement.TryGetProperty(name, out var val) && val.ValueKind != JsonValueKind.Null,
                    $"{t.Name}.{name} was added after hash schema v1 but a fresh record serializes it: make it nullable with a null default "
                    + "(absent = null = omitted from ContentHash) or [JsonIgnore(Condition = WhenWritingDefault)], so existing hashes don't change");
        }
    }
}

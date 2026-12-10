using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Wafra.Core;
using Wafra.UI;
using Wafra.UI.Services;
using Wafra.UI.Services.Sync;
using Xunit;

namespace Wafra.UI.Tests;

public class HouseholdKeyTests
{
    [Fact]
    public void InviteLinkAndAppLinkRoundTrip()
    {
        var k = HouseholdKey.Create();
        var link = k.InviteLink("https://example.test/");
        Assert.StartsWith("https://example.test/join.html#k=", link);
        Assert.True(HouseholdKey.TryParse(link, out var a));
        Assert.True(HouseholdKey.TryParse("wafra://join?k=" + k.Code, out var b));
        Assert.True(HouseholdKey.TryParse("  " + k.Code + " ", out var c));
        Assert.True(HouseholdKey.TryParse("Join us: " + link + "\nKeep it private", out var d));
        Assert.All(new[] { a, b, c, d }, x => Assert.Equal(k.HouseholdId, x.HouseholdId));
        Assert.Equal(43, k.HouseholdId.Length);
        Assert.NotEqual(k.Code, k.HouseholdId); // the server-visible id never reveals the secret
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://example.test/join.html")]
    [InlineData("https://example.test/join.html#k=short")]
    [InlineData("wafra://join?k=!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!")]
    public void RejectsInvalidInvites(string? text) => Assert.False(HouseholdKey.TryParse(text, out _));

    [Fact]
    public void DistinctHouseholdsAndDevices()
    {
        var k1 = HouseholdKey.Create(); var k2 = HouseholdKey.Create();
        Assert.NotEqual(k1.HouseholdId, k2.HouseholdId);
        Assert.NotEqual(k1.DeviceTag("d1"), k1.DeviceTag("d2"));
        Assert.NotEqual(k1.DeviceTag("d1"), k2.DeviceTag("d1"));
        Assert.Equal(22, k1.DeviceTag("d1").Length);
    }
}

public class SyncCryptoTests
{
    [Fact]
    public void SealOpenRoundTripAndTamperDetection()
    {
        var k = HouseholdKey.Create();
        var json = "{\"note\":\"مرحبا\"}" + new string('x', 5000);
        var ad = SyncCrypto.AssociatedData(k.HouseholdId, "tag", 7);
        var blob = SyncCrypto.Seal(k.EncryptionKey, json, ad);
        Assert.Equal(json, SyncCrypto.Open(k.EncryptionKey, blob, ad));
        Assert.True(blob.Length < json.Length); // compressed before encryption

        Assert.ThrowsAny<CryptographicException>(() => SyncCrypto.Open(HouseholdKey.Create().EncryptionKey, blob, ad)); // other household
        Assert.ThrowsAny<CryptographicException>(() => SyncCrypto.Open(k.EncryptionKey, blob, SyncCrypto.AssociatedData(k.HouseholdId, "tag", 8))); // replay as another generation
        blob[^20] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => SyncCrypto.Open(k.EncryptionKey, blob, ad)); // tampered
    }
}

public class HouseholdSyncTests
{
    private sealed class MemoryCloud : IHouseholdCloud
    {
        public readonly Dictionary<(string, string), (DeviceHead Head, byte[] Blob)> Docs = new();
        public int Writes;
        public Task<IReadOnlyList<DeviceHead>> ListAsync(string hid, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DeviceHead>>(Docs.Where(d => d.Key.Item1 == hid).Select(d => d.Value.Head).ToList());
        public Task<byte[]?> ReadAsync(string hid, DeviceHead head, CancellationToken ct = default) =>
            Task.FromResult(Docs.TryGetValue((hid, head.DeviceTag), out var d) && d.Head.Generation == head.Generation ? d.Blob : null);
        public Task WriteAsync(string hid, string tag, long gen, byte[] blob, DeviceHead? previous, CancellationToken ct = default)
        {
            Writes++;
            Docs[(hid, tag)] = (new DeviceHead(tag, gen, 1), blob);
            return Task.CompletedTask;
        }
        public Task DeleteAsync(string hid, DeviceHead head, CancellationToken ct = default) { Docs.Remove((hid, head.DeviceTag)); return Task.CompletedTask; }
    }

    private sealed class MemoryLocal : ISyncLocalStore
    {
        private readonly Dictionary<string, string> _d = new();
        public Task<string?> GetAsync(string key) => Task.FromResult(_d.TryGetValue(key, out var v) ? v : null);
        public Task SetAsync(string key, string? value) { if (value is null) _d.Remove(key); else _d[key] = value; return Task.CompletedTask; }
    }

    private static readonly HouseholdSyncOptions Opt = new()
    {
        FirebaseProjectId = "p", FirebaseApiKey = "k", InviteBaseUrl = "https://example.test", PollInterval = TimeSpan.FromHours(1),
    };

    private static async Task<(AppState App, HouseholdSyncService Sync, ServiceProvider Sp)> PhoneAsync(MemoryCloud cloud)
    {
        var st = WafraService.DefaultState("en");
        st.Settings.Onboarded = true;
        var sc = new ServiceCollection();
        sc.AddSingleton<IWafraStore>(new InMemoryWafraStore(st));
        sc.AddSingleton<IPlatformServices>(new FakePlatform());
        sc.AddWafraUI();
        var sp = sc.BuildServiceProvider();
        var app = sp.GetRequiredService<AppState>();
        await app.InitializeAsync();
        var sync = new HouseholdSyncService(app, cloud, new MemoryLocal(), Opt);
        return (app, sync, sp);
    }

    private static Task AddAsync(AppState app, string id, decimal amount) =>
        app.ActAsync(s => app.Core.AddTx(s, new TxInput { Id = id, Amount = amount, CatId = "cat_food", WalletId = "w_cash" }));

    [Fact]
    public async Task TwoPhonesConvergeAndThenGoQuiet()
    {
        var cloud = new MemoryCloud();
        var (a, syncA, spA) = await PhoneAsync(cloud);
        var (b, syncB, spB) = await PhoneAsync(cloud);
        using (spA) using (spB)
        {
            Assert.NotEqual(a.State.Settings.DeviceId, b.State.Settings.DeviceId);
            await AddAsync(a, "t_a", 5);
            var link = await syncA.CreateAsync();
            Assert.True(HouseholdKey.TryParse(link, out var key));

            await AddAsync(b, "t_b", 7);
            await syncB.JoinAsync(key);
            Assert.Contains(b.State.Tx, t => t.Id == "t_a");   // B received A's entry
            await syncA.SyncNowAsync();
            Assert.Contains(a.State.Tx, t => t.Id == "t_b");   // A received B's entry
            Assert.Equal(AppState.LedgerFingerprint(a.State), AppState.LedgerFingerprint(b.State));
            Assert.Equal(1, syncA.PartnerDevices);

            // converged: further rounds write nothing
            await syncB.SyncNowAsync(); await syncA.SyncNowAsync();
            var writes = cloud.Writes;
            await syncB.SyncNowAsync(); await syncA.SyncNowAsync();
            Assert.Equal(writes, cloud.Writes);

            // a deletion on one phone reaches the other
            await a.ActAsync(s => a.Core.DeleteTx(s, "t_b"));
            await syncA.SyncNowAsync(); await syncB.SyncNowAsync();
            Assert.DoesNotContain(b.State.Tx, t => t.Id == "t_b" && !t.Deleted);

            // the server only ever holds ciphertext
            foreach (var (_, blob) in cloud.Docs.Values)
                Assert.DoesNotContain("t_a", System.Text.Encoding.UTF8.GetString(blob));
            Assert.Null(syncA.ErrorCode); Assert.Null(syncB.ErrorCode);

            await syncB.LeaveAsync();
            Assert.False(syncB.IsJoined);
            Assert.Single(cloud.Docs);
        }
    }

    [Fact]
    public async Task WrongKeyIsReportedNotMerged()
    {
        var cloud = new MemoryCloud();
        var (a, syncA, spA) = await PhoneAsync(cloud);
        using (spA)
        {
            await syncA.CreateAsync();
            var hid = cloud.Docs.Keys.Single().Item1;
            cloud.Docs[(hid, "intruderxxxxxxxxxxxxxx")] = (new DeviceHead("intruderxxxxxxxxxxxxxx", 1, 1), new byte[64]);
            await syncA.SyncNowAsync();
            Assert.Equal("key", syncA.ErrorCode);
            Assert.Equal(SyncPhase.Error, syncA.Phase);
        }
    }
}

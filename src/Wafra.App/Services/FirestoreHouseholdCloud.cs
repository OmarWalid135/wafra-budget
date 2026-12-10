using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

using Wafra.UI.Services.Sync;

namespace Wafra.App.Services;

/// <summary>
/// <see cref="IHouseholdCloud"/> on Cloud Firestore (host-side: the shared Wafra.UI/Core never reference a network API,
/// see PrivacyClaimTests) through its REST API (no Firebase SDK: works on every host that has
/// HttpClient). Each phone signs in anonymously (Firebase Auth REST); the security rules (firebase/firestore.rules) admit
/// only signed-in clients, only under <c>households/{43-char id}/devices|chunks</c>, with size caps.
/// <para>Layout: <c>households/{hid}/devices/{tag}</c> = {g: generation, n: chunk count};
/// <c>households/{hid}/chunks/{tag}_{g}_{i}</c> = {d: bytes}. A push is one atomic commit (new chunks + head + delete of the
/// previous generation's chunks), so a reader sees either the old or the new snapshot, never a mix.</para>
/// </summary>
public sealed class FirestoreHouseholdCloud : IHouseholdCloud
{
    /// <summary>Firestore caps a document at 1 MiB; chunks stay well below it.</summary>
    public const int ChunkBytes = 700_000;
    private const string RefreshKey = "sync.auth.refresh";

    private readonly HttpClient _http;
    private readonly HouseholdSyncOptions _opt;
    private readonly ISyncLocalStore _store;
    private readonly SemaphoreSlim _authLock = new(1, 1);
    private string? _idToken;
    private DateTimeOffset _idTokenExpires;

    public FirestoreHouseholdCloud(HttpClient http, HouseholdSyncOptions options, ISyncLocalStore store)
    {
        _http = http; _opt = options; _store = store;
    }

    private string Db => $"projects/{_opt.FirebaseProjectId}/databases/(default)/documents";
    private const string Api = "https://firestore.googleapis.com/v1/";
    private string HeadName(string hid, string tag) => $"{Db}/households/{hid}/devices/{tag}";
    private string ChunkName(string hid, string tag, long gen, int i) => $"{Db}/households/{hid}/chunks/{tag}_{gen}_{i}";

    public async Task<IReadOnlyList<DeviceHead>> ListAsync(string householdId, CancellationToken ct = default)
    {
        var res = new List<DeviceHead>();
        string? page = null;
        do
        {
            var url = $"{Api}{Db}/households/{householdId}/devices?pageSize=100" + (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page));
            var doc = await SendAsync(HttpMethod.Get, url, null, ct);
            foreach (var d in doc?["documents"]?.AsArray() ?? new JsonArray())
            {
                var name = (string?)d?["name"] ?? "";
                var f = d?["fields"];
                if (!long.TryParse((string?)f?["g"]?["integerValue"], out var g) || !int.TryParse((string?)f?["n"]?["integerValue"], out var n)) continue;
                res.Add(new DeviceHead(name[(name.LastIndexOf('/') + 1)..], g, n));
            }
            page = (string?)doc?["nextPageToken"];
        } while (page is not null);
        return res;
    }

    public async Task<byte[]?> ReadAsync(string householdId, DeviceHead head, CancellationToken ct = default)
    {
        if (head.Chunks is < 1 or > 64) return null;
        var names = Enumerable.Range(0, head.Chunks).Select(i => ChunkName(householdId, head.DeviceTag, head.Generation, i)).ToList();
        var body = new JsonObject { ["documents"] = new JsonArray(names.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()) };
        var arr = await SendAsync(HttpMethod.Post, $"{Api}{Db}:batchGet", body, ct);
        var parts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var r in arr?.AsArray() ?? new JsonArray())
        {
            var found = r?["found"];
            if (found is null) continue;
            var b64 = (string?)found["fields"]?["d"]?["bytesValue"];
            if (b64 is null) continue;
            parts[(string?)found["name"] ?? ""] = Convert.FromBase64String(b64);
        }
        if (names.Any(n => !parts.ContainsKey(n))) return null; // replaced by a newer generation meanwhile
        using var ms = new MemoryStream();
        foreach (var n in names) ms.Write(parts[n]);
        return ms.ToArray();
    }

    public async Task WriteAsync(string householdId, string deviceTag, long generation, byte[] blob, DeviceHead? previous, CancellationToken ct = default)
    {
        var writes = new JsonArray();
        var count = 0;
        for (var off = 0; off < blob.Length || count == 0; off += ChunkBytes, count++)
        {
            var len = Math.Min(ChunkBytes, blob.Length - off);
            writes.Add(new JsonObject
            {
                ["update"] = new JsonObject
                {
                    ["name"] = ChunkName(householdId, deviceTag, generation, count),
                    ["fields"] = new JsonObject { ["d"] = new JsonObject { ["bytesValue"] = Convert.ToBase64String(blob, off, Math.Max(0, len)) } },
                },
            });
        }
        writes.Add(new JsonObject
        {
            ["update"] = new JsonObject
            {
                ["name"] = HeadName(householdId, deviceTag),
                ["fields"] = new JsonObject
                {
                    ["g"] = new JsonObject { ["integerValue"] = generation.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    ["n"] = new JsonObject { ["integerValue"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                },
            },
        });
        if (previous is not null && previous.Generation != generation)
            for (var i = 0; i < previous.Chunks; i++) writes.Add(new JsonObject { ["delete"] = ChunkName(householdId, deviceTag, previous.Generation, i) });
        await SendAsync(HttpMethod.Post, $"{Api}{Db}:commit", new JsonObject { ["writes"] = writes }, ct);
    }

    public async Task DeleteAsync(string householdId, DeviceHead head, CancellationToken ct = default)
    {
        var writes = new JsonArray { new JsonObject { ["delete"] = HeadName(householdId, head.DeviceTag) } };
        for (var i = 0; i < head.Chunks; i++) writes.Add(new JsonObject { ["delete"] = ChunkName(householdId, head.DeviceTag, head.Generation, i) });
        await SendAsync(HttpMethod.Post, $"{Api}{Db}:commit", new JsonObject { ["writes"] = writes }, ct);
    }

    // ------------------------------------------------------------------ HTTP + anonymous auth

    /// <summary>Network failures (no connection, DNS, timeout) surface as <see cref="HouseholdSyncException"/> "offline",
    /// so the shared sync service never needs a network type.</summary>
    private async Task<JsonNode?> SendAsync(HttpMethod method, string url, JsonNode? body, CancellationToken ct)
    {
        try { return await SendCoreAsync(method, url, body, ct); }
        catch (HttpRequestException) { throw new HouseholdSyncException("offline"); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new HouseholdSyncException("offline"); }
    }

    private async Task<JsonNode?> SendCoreAsync(HttpMethod method, string url, JsonNode? body, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = await TokenAsync(forceRefresh: attempt > 0, ct);
            using var req = new HttpRequestMessage(method, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0) continue;
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) throw new HouseholdSyncException(resp.StatusCode == HttpStatusCode.Forbidden ? "denied" : "http_" + (int)resp.StatusCode);
            return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
        }
    }

    private async Task<string> TokenAsync(bool forceRefresh, CancellationToken ct)
    {
        await _authLock.WaitAsync(ct);
        try
        {
            if (!forceRefresh && _idToken is not null && DateTimeOffset.UtcNow < _idTokenExpires) return _idToken;
            var refresh = await _store.GetAsync(RefreshKey);
            JsonNode? r = null;
            if (refresh is not null)
            {
                using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh });
                using var resp = await _http.PostAsync("https://securetoken.googleapis.com/v1/token?key=" + Uri.EscapeDataString(_opt.FirebaseApiKey), form, ct);
                if (resp.IsSuccessStatusCode)
                {
                    r = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
                    Set((string?)r?["id_token"], (string?)r?["refresh_token"], (string?)r?["expires_in"]);
                }
            }
            if (r is null)
            {
                // Anonymous Firebase account: no name, email or phone; it only lets the security rules require a signed-in client.
                using var content = new StringContent("{\"returnSecureToken\":true}", Encoding.UTF8, "application/json");
                using var resp = await _http.PostAsync("https://identitytoolkit.googleapis.com/v1/accounts:signUp?key=" + Uri.EscapeDataString(_opt.FirebaseApiKey), content, ct);
                if (!resp.IsSuccessStatusCode) throw new HouseholdSyncException("auth");
                r = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
                Set((string?)r?["idToken"], (string?)r?["refreshToken"], (string?)r?["expiresIn"]);
            }
            if (_idToken is null) throw new HouseholdSyncException("auth");
            var newRefresh = (string?)r?["refresh_token"] ?? (string?)r?["refreshToken"];
            if (newRefresh is not null && newRefresh != refresh) await _store.SetAsync(RefreshKey, newRefresh);
            return _idToken;
        }
        finally { _authLock.Release(); }

        void Set(string? id, string? _, string? expiresIn)
        {
            _idToken = id;
            var secs = int.TryParse(expiresIn, out var s) ? s : 3600;
            _idTokenExpires = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, secs - 120));
        }
    }
}

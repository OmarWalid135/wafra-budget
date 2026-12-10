using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Wafra.UI.Services.Sync;

/// <summary>
/// The household secret (32 random bytes) shared once through the invite link. Everything else is derived from it:
/// <list type="bullet">
/// <item><see cref="HouseholdId"/>: the Firestore path segment. A one-way hash, so the server never learns the secret.</item>
/// <item><see cref="EncryptionKey"/>: the AES-256-GCM key. Only phones holding the link can read the synced data.</item>
/// <item><see cref="DeviceTag"/>: this phone's document name in the household (hides the raw device id).</item>
/// </list>
/// The link carries the secret after <c>#</c> (web) or in <c>?k=</c> (app scheme); a URL fragment is never sent to a server.
/// </summary>
public sealed partial class HouseholdKey
{
    public const int SecretBytes = 32;
    private readonly byte[] _secret;

    private HouseholdKey(byte[] secret) => _secret = secret;

    public static HouseholdKey Create() => new(RandomNumberGenerator.GetBytes(SecretBytes));

    /// <summary>The secret as base64url (43 characters): what the invite link and local storage hold.</summary>
    public string Code => B64Url(_secret);

    public string HouseholdId => B64Url(SHA256.HashData(Concat("wafra-hh-v1|id|", _secret)));

    public byte[] EncryptionKey => HMACSHA256.HashData(_secret, Encoding.ASCII.GetBytes("wafra-hh-v1|enc"));

    public string DeviceTag(string deviceId) =>
        B64Url(HMACSHA256.HashData(_secret, Encoding.UTF8.GetBytes("wafra-hh-v1|dev|" + deviceId)))[..22];

    /// <summary>The link the partner taps: the web page opens the app (or explains how to get it).</summary>
    public string InviteLink(string inviteBaseUrl) => inviteBaseUrl.TrimEnd('/') + "/join.html#k=" + Code;

    /// <summary>Accepts the bare code, an https invite link (<c>#k=</c>) or an app link (<c>wafra://join?k=</c>).</summary>
    public static bool TryParse(string? text, out HouseholdKey key)
    {
        key = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        var m = KeyParam().Match(t);
        var code = m.Success ? m.Groups[1].Value : t;
        if (code.Length != 43 || !CodeChars().IsMatch(code)) return false;
        byte[] bytes;
        try { bytes = FromB64Url(code); } catch (FormatException) { return false; }
        if (bytes.Length != SecretBytes) return false;
        key = new HouseholdKey(bytes);
        return true;
    }

    private static byte[] Concat(string prefix, byte[] b)
    {
        var p = Encoding.ASCII.GetBytes(prefix);
        var r = new byte[p.Length + b.Length];
        p.CopyTo(r, 0); b.CopyTo(r, p.Length);
        return r;
    }

    internal static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromB64Url(string s)
    {
        var t = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(t + new string('=', (4 - t.Length % 4) % 4));
    }

    [GeneratedRegex(@"[#?&]k=([A-Za-z0-9_-]{43})(?![A-Za-z0-9_-])")]
    private static partial Regex KeyParam();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{43}$")]
    private static partial Regex CodeChars();
}

using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Wafra.Core;

/// <summary>
/// Verifies an ECDSA P-256 / SHA-256 signature (IEEE P1363 r||s, 64 bytes) over a Pro code payload (see <see cref="ProCode"/>).
/// Async because the web host verifies with WebCrypto:
/// crypto.subtle.verify({name:'ECDSA', hash:'SHA-256'}, importKey('spki', ProductionPublicKeySpki), signature, payload).
/// Native hosts use <see cref="EcdsaEntitlementVerifier"/> (later: store purchases).
/// </summary>
public interface IEntitlementVerifier
{
    Task<bool> VerifyAsync(byte[] payload, byte[] signature);
}

/// <summary>.NET ECDsa verifier (MAUI/desktop/tests/issuer). Not available in browser WASM: use a WebCrypto verifier there.</summary>
[UnsupportedOSPlatform("browser")]
public sealed class EcdsaEntitlementVerifier : IEntitlementVerifier
{
    private readonly byte[] _spki;
    /// <param name="publicKeySpkiBase64">SubjectPublicKeyInfo (DER, base64); default = <see cref="ProCode.ProductionPublicKeySpki"/>.
    /// An empty key verifies nothing (Pro stays locked).</param>
    public EcdsaEntitlementVerifier(string? publicKeySpkiBase64 = null) =>
        _spki = Convert.FromBase64String(publicKeySpkiBase64 ?? ProCode.ProductionPublicKeySpki);

    public Task<bool> VerifyAsync(byte[] payload, byte[] signature)
    {
        if (_spki.Length == 0) return Task.FromResult(false);
        try
        {
            using var ec = ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(_spki, out _);
            return Task.FromResult(ec.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        }
        catch (CryptographicException) { return Task.FromResult(false); }
    }
}

/// <summary>A parsed (NOT yet verified) Pro code.</summary>
public sealed record ProCodeParts(string Code, byte[] Payload, byte[] Signature, string Id, DateOnly Issued);

/// <summary>
/// Pro unlock codes v1 (ECDSA P-256 signed entitlements):
/// <code>WAFRA1-&lt;base64url(payload)&gt;.&lt;base64url(signature)&gt;</code>
///   payload   = UTF-8 bytes of <c>wafra-pro|v1|&lt;ID: A-Z0-9, 1-32 chars&gt;|&lt;issued yyyy-MM-dd&gt;</c>
///   signature = ECDSA P-256 + SHA-256 over the payload bytes, IEEE P1363 r||s (64 bytes) = WebCrypto's native format
///   base64url = RFC 4648 §5, no padding. Whitespace inside a pasted code is ignored; the prefix is case-insensitive.
/// Core only parses and VERIFIES; codes are issued by tools/WafraProIssuer with a private key kept outside the repo.
/// JS compatibility: the JS prototype (app/core.js, tools/gen-pro-code.js) still uses FNV-1a "WAFRA-XXXX-YYYY" checksum
/// codes. Those are forgeable (the generator ships in the client) and are NOT accepted by the C# apps. Backups never
/// carry Pro: export omits ProCode and import/merge ignore it.
/// </summary>
public static class ProCode
{
    public const string Prefix = "WAFRA1-";
    private const string PayloadTag = "wafra-pro|v1|";

    // DEV KEY — owner replaces with production key before release
    // Generate the owner's key with: dotnet run --project tools/WafraProIssuer -- keygen <path OUTSIDE the repo>
    public const string ProductionPublicKeySpki =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE80KFE4OuV8yqei8Jug+ZPEkxNhsA6ZCkpRPVRzKJOx7y7O+RsHsmI7K9ft1D6kp+X/gGSJMpIht051S39J/JJw==";

    public static byte[] BuildPayload(string id, DateOnly issued) =>
        Encoding.UTF8.GetBytes(PayloadTag + id.ToUpperInvariant() + "|" + issued.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    public static string Format(byte[] payload, byte[] signature) => Prefix + B64Url(payload) + "." + B64Url(signature);

    /// <summary>Syntax check only (no signature check).</summary>
    public static bool TryParse(string? code, out ProCodeParts? parts)
    {
        parts = null;
        if (string.IsNullOrWhiteSpace(code)) return false;
        var c = new string(code.Where(ch => !char.IsWhiteSpace(ch)).ToArray());
        if (!c.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return false;
        c = Prefix + c[Prefix.Length..];
        var body = c[Prefix.Length..].Split('.');
        if (body.Length != 2) return false;
        var payload = FromB64Url(body[0]); var sig = FromB64Url(body[1]);
        if (payload is null || sig is null || sig.Length != 64) return false;
        string text;
        try { text = new UTF8Encoding(false, true).GetString(payload); } catch (ArgumentException) { return false; }
        if (!text.StartsWith(PayloadTag, StringComparison.Ordinal)) return false;
        var f = text[PayloadTag.Length..].Split('|');
        if (f.Length != 2 || f[0].Length is < 1 or > 32 || !f[0].All(ch => char.IsAsciiDigit(ch) || char.IsAsciiLetterUpper(ch))
            || !IsoDate.TryParse(f[1], out var issued)) return false;
        parts = new ProCodeParts(c, payload, sig, f[0], issued);
        return true;
    }

    public static bool IsWellFormed(string? code) => TryParse(code, out _);

    internal static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    internal static byte[]? FromB64Url(string s)
    {
        if (s.Length == 0 || s.Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'))) return null;
        var t = s.Replace('-', '+').Replace('_', '/');
        switch (t.Length % 4) { case 1: return null; case 2: t += "=="; break; case 3: t += "="; break; }
        try { return Convert.FromBase64String(t); } catch (FormatException) { return null; }
    }
}

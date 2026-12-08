using Microsoft.JSInterop;
using Wafra.Core;

namespace Wafra.Web.Services;

/// <summary>
/// W09/W12: verifies signed Pro codes in the browser with WebCrypto (ECDSA P-256, SHA-256, P1363 signature).
/// .NET's ECDsa is not available in browser WASM, hence JS interop (wwwroot/js/wafra-web.js → verifyP256).
/// The public key comes ONLY from <see cref="ProCode.ProductionPublicKeySpki"/> (single source in Core);
/// the private key never exists in the repo. Fails closed: placeholder/invalid key, no crypto.subtle
/// (non-HTTPS origin) or any error → false.
/// </summary>
public sealed class WebCryptoEntitlementVerifier(WafraWebJs js) : IEntitlementVerifier
{
    private static readonly string? Spki = ValidSpki(ProCode.ProductionPublicKeySpki);

    public async Task<bool> VerifyAsync(byte[] payload, byte[] signature)
    {
        if (Spki is null || payload is null || signature is null || signature.Length != 64) return false;
        try
        {
            var module = await js.ModuleAsync();
            return await module.InvokeAsync<bool>("verifyP256", Spki, Convert.ToBase64String(payload), Convert.ToBase64String(signature));
        }
        catch (JSException)
        {
            return false;
        }
    }

    private static string? ValidSpki(string? b64)
    {
        if (string.IsNullOrWhiteSpace(b64)) return null;
        try { return Convert.FromBase64String(b64).Length > 26 ? b64 : null; }
        catch (FormatException) { return null; }
    }
}

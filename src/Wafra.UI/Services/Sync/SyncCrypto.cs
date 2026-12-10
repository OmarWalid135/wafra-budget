using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Wafra.UI.Services.Sync;

/// <summary>
/// End-to-end encryption of a household snapshot: gzip(JSON) sealed with AES-256-GCM.
/// Blob layout: <c>[1 byte format = 1][12 byte nonce][ciphertext][16 byte tag]</c>. The associated data binds the blob to
/// its household, device and generation, so a blob copied to another path or replayed as another generation fails to open.
/// </summary>
public static class SyncCrypto
{
    public const byte Format = 1;
    private const int NonceSize = 12, TagSize = 16;

    /// <summary>AES-GCM is unavailable in browsers (Blazor WebAssembly): sync is offered only where this is true.</summary>
    public static bool IsSupported => AesGcm.IsSupported;

    public static byte[] Seal(byte[] key, string json, string associatedData)
    {
        var plain = Gzip(Encoding.UTF8.GetBytes(json));
        var blob = new byte[1 + NonceSize + plain.Length + TagSize];
        blob[0] = Format;
        var nonce = blob.AsSpan(1, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plain, blob.AsSpan(1 + NonceSize, plain.Length), blob.AsSpan(1 + NonceSize + plain.Length, TagSize),
            Encoding.UTF8.GetBytes(associatedData));
        return blob;
    }

    /// <summary>Returns the JSON, or throws <see cref="CryptographicException"/> (wrong key, tampered or foreign blob).</summary>
    public static string Open(byte[] key, byte[] blob, string associatedData)
    {
        if (blob.Length < 1 + NonceSize + TagSize || blob[0] != Format) throw new CryptographicException("format");
        var len = blob.Length - 1 - NonceSize - TagSize;
        var plain = new byte[len];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(blob.AsSpan(1, NonceSize), blob.AsSpan(1 + NonceSize, len), blob.AsSpan(1 + NonceSize + len, TagSize), plain,
            Encoding.UTF8.GetBytes(associatedData));
        return Encoding.UTF8.GetString(Gunzip(plain));
    }

    public static string AssociatedData(string householdId, string deviceTag, long generation) =>
        $"wafra-hh-v1|{householdId}|{deviceTag}|{generation}";

    private static byte[] Gzip(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true)) gz.Write(data);
        return ms.ToArray();
    }

    private static byte[] Gunzip(byte[] data)
    {
        using var gz = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        gz.CopyTo(ms);
        return ms.ToArray();
    }
}

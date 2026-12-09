using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wafra.Core;

namespace Wafra.Mcp;

/// <summary>
/// W57: FROZEN port of Core's ContentHash as it shipped in f7a8885 (hash schema 1, replaced in 477a8cf). The f7a8885 MCP stored
/// these digests in its journal without a schema id, so undo can only trust such an entry if the record still has exactly that
/// digest. Rules: the entity's stored JSON, object keys sorted ordinally, top-level updatedAt/deviceId dropped, every default
/// value (null, false, 0 at any scale, "", [], all-default object) dropped, numbers scale-free invariant, strings escaping only
/// '"', '\' and control chars (\u00xx lowercase); lowercase hex SHA-256 of the UTF-8. Pinned by a test to the literal schema-1
/// digest 9bace74b… — never change this file.
/// </summary>
internal static class LegacyContentHashV1
{
    public const int Schema = 1;
    private static readonly string[] VersionKeys = { "updatedAt", "deviceId" };

    public static string Hash(SyncEntity e) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalJson(e))));

    public static string CanonicalJson(SyncEntity e)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(e, e.GetType(), WafraJson.Options));
        var sb = new StringBuilder();
        Write(doc.RootElement, sb, topLevel: true);
        return sb.ToString();
    }

    private static void Write(JsonElement v, StringBuilder sb, bool topLevel = false)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.Object:
                sb.Append('{');
                var first = true;
                foreach (var p in v.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (IsDefault(p.Value) || (topLevel && VersionKeys.Contains(p.Name))) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(p.Name, sb);
                    sb.Append(':');
                    Write(p.Value, sb);
                }
                sb.Append('}');
                break;
            case JsonValueKind.Array:
                sb.Append('[');
                var i = 0;
                foreach (var x in v.EnumerateArray()) { if (i++ > 0) sb.Append(','); Write(x, sb); }
                sb.Append(']');
                break;
            case JsonValueKind.String: WriteString(v.GetString()!, sb); break;
            case JsonValueKind.Number: sb.Append(Number(v.GetRawText())); break;
            case JsonValueKind.True: sb.Append("true"); break;
            case JsonValueKind.False: sb.Append("false"); break;
            default: sb.Append("null"); break;
        }
    }

    private static void WriteString(string s, StringBuilder sb)
    {
        sb.Append('"');
        foreach (var ch in s)
        {
            if (ch == '"') sb.Append("\\\"");
            else if (ch == '\\') sb.Append("\\\\");
            else if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
            else sb.Append(ch);
        }
        sb.Append('"');
    }

    private static bool IsDefault(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False => true,
        JsonValueKind.Number => Number(v.GetRawText()) == "0",
        JsonValueKind.String => v.GetString()!.Length == 0,
        JsonValueKind.Array => v.GetArrayLength() == 0,
        JsonValueKind.Object => v.EnumerateObject().All(p => IsDefault(p.Value)),
        _ => false,
    };

    private static string Number(string raw)
    {
        if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return raw.ToLowerInvariant();
        if (d == 0m) return "0";
        d /= 1.0000000000000000000000000000m;
        return d.ToString(CultureInfo.InvariantCulture);
    }
}

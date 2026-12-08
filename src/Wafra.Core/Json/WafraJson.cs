using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Wafra.Core;

/// <summary>Strict 'yyyy-MM-dd'.</summary>
public sealed class IsoDateConverter : JsonConverter<DateOnly>
{
    public override DateOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String || !IsoDate.TryParse(reader.GetString(), out var d))
            throw new JsonException("date");
        return d;
    }
    public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToIso());
}

/// <summary>Local time of day as "HH:mm" (reads "H:mm", "HH:mm" or "HH:mm:ss").</summary>
public sealed class HhmmTimeConverter : JsonConverter<TimeOnly>
{
    private static readonly string[] Formats = { "HH:mm", "H:mm", "HH:mm:ss", "H:mm:ss" };
    public override TimeOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String ||
            !TimeOnly.TryParseExact(reader.GetString(), Formats, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var t))
            throw new JsonException("time");
        return t;
    }
    public override void Write(Utf8JsonWriter writer, TimeOnly value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
}

/// <summary>Optional 'yyyy-MM-dd'; "" and null read as null (JS optDate).</summary>
public sealed class OptionalIsoDateConverter : JsonConverter<DateOnly?>
{
    public override bool HandleNull => true;
    public override DateOnly? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType != JsonTokenType.String) throw new JsonException("date");
        var s = reader.GetString();
        if (string.IsNullOrEmpty(s)) return null;
        return IsoDate.TryParse(s, out var d) ? d : throw new JsonException("date");
    }
    public override void Write(Utf8JsonWriter writer, DateOnly? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteNullValue(); else writer.WriteStringValue(value.Value.ToIso());
    }
}

/// <summary>LocalizedText from {"en","ar"} or a plain string.</summary>
public sealed class LocalizedTextConverter : JsonConverter<LocalizedText>
{
    public override LocalizedText? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType == JsonTokenType.String) { var s = reader.GetString(); return new LocalizedText(s, s); }
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("name");
        var t = new LocalizedText();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var prop = reader.GetString();
            reader.Read();
            string? v = reader.TokenType switch
            {
                JsonTokenType.String => reader.GetString(),
                JsonTokenType.Null => null,
                _ => throw new JsonException("name"),
            };
            if (prop == "en") t.En = v; else if (prop == "ar") t.Ar = v;
        }
        return t;
    }
    public override void Write(Utf8JsonWriter writer, LocalizedText value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("en", value.En);
        writer.WriteString("ar", value.Ar);
        writer.WriteEndObject();
    }
}

/// <summary>Source-generated metadata (trim/AOT friendly, Blazor WASM safe).</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true,
    Converters = new[] { typeof(IsoDateConverter), typeof(OptionalIsoDateConverter), typeof(LocalizedTextConverter), typeof(HhmmTimeConverter) })]
[JsonSerializable(typeof(WafraBackup))]
[JsonSerializable(typeof(WafraState))]
public partial class WafraJsonContext : JsonSerializerContext { }

/// <summary>JSON entry points. Use <see cref="Options"/> for stores (camelCase, JS-compatible).</summary>
public static class WafraJson
{
    public static readonly JsonSerializerOptions Options = new(WafraJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static JsonTypeInfo<T> Info<T>() => (JsonTypeInfo<T>)Options.GetTypeInfo(typeof(T));

    public static string SerializeState(WafraState s) => JsonSerializer.Serialize(s, Info<WafraState>());
    public static WafraState? DeserializeState(string json) => JsonSerializer.Deserialize(json, Info<WafraState>());
    public static string SerializeBackup(WafraBackup b) => JsonSerializer.Serialize(b, Info<WafraBackup>());
    public static WafraState? DeserializeState(JsonElement e) => e.Deserialize(Info<WafraState>());
    /// <summary>
    /// W08: schema version of a stored state JSON (root "version") or of a backup envelope (its state.version, else the
    /// envelope version), WITHOUT typed deserialization. null when absent or unparseable. Hosts: if the result is greater
    /// than WafraService.StateVersion, do not load/overwrite the ledger (show err_newer_version: "update the app").
    /// </summary>
    public static int? PeekVersion(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json.TrimStart('\uFEFF'));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (root.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.Object
                && st.TryGetProperty("version", out var sv) && sv.TryGetInt32(out var svi)) return svi;
            return root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var vi) ? vi : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Deep copy through JSON.</summary>
    public static WafraState Clone(WafraState s) => DeserializeState(SerializeState(s))!;
}

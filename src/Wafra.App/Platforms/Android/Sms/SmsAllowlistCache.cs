#if WAFRA_SMS
using System.Text.Json;

namespace Wafra.App.Services;

/// <summary>
/// Normalized sender IDs the user approved (empty = SMS capture off). Written after every save, read by
/// <see cref="Wafra.App.Platforms.Android.Sms.SmsReceiver"/>. Contains no message content.
/// </summary>
public static class SmsAllowlistCache
{
    // W73: file access (and its lock) lives in SmsAllowlistFile, shared with Delete all data.
    private static string Dir => FileSystem.AppDataDirectory;

    public static void Write(IReadOnlyList<string> senders)
    {
        try
        {
            var json = JsonSerializer.Serialize(senders.ToArray(), SmsCacheJson.Default.StringArray);
            SmsAllowlistFile.Write(Dir, json);
        }
        catch (Exception ex)
        {
            Android.Util.Log.Warn("Wafra", "SMS allowlist cache write failed: " + ex.GetType().Name);
        }
    }

    public static HashSet<string> Read()
    {
        try
        {
            var json = SmsAllowlistFile.Read(Dir);
            if (json is null) return [];
            return [.. JsonSerializer.Deserialize(json, SmsCacheJson.Default.StringArray) ?? []];
        }
        catch
        {
            return [];
        }
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string[]))]
internal sealed partial class SmsCacheJson : System.Text.Json.Serialization.JsonSerializerContext;
#endif

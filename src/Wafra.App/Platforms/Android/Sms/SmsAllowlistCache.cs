#if WAFRA_SMS
using System.Text.Json;

namespace Wafra.App.Services;

/// <summary>
/// Normalized sender IDs the user approved (empty = SMS capture off). Written after every save, read by
/// <see cref="Wafra.App.Platforms.Android.Sms.SmsReceiver"/>. Contains no message content.
/// </summary>
public static class SmsAllowlistCache
{
    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(FileSystem.AppDataDirectory, "sms-allowlist.json");

    public static void Write(IReadOnlyList<string> senders)
    {
        try
        {
            var json = JsonSerializer.Serialize(senders.ToArray(), SmsCacheJson.Default.StringArray);
            lock (Gate)
            {
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, FilePath, overwrite: true);
            }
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
            string json;
            lock (Gate)
            {
                if (!File.Exists(FilePath)) return [];
                json = File.ReadAllText(FilePath);
            }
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

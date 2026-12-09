namespace Wafra.App.Services;

/// <summary>
/// The Android SMS sender-allowlist cache file (sender IDs only, no message content): <c>sms-allowlist.json</c> next to the
/// ledger, written atomically through <c>sms-allowlist.json.tmp</c>. Plain file I/O without MAUI types, so it is unit-tested
/// on desktop. W73: Delete all data removes BOTH files under the same lock as the writer, so a write in flight can neither
/// leave a <c>.tmp</c> behind nor recreate the cache after the purge deleted it.
/// </summary>
public static class SmsAllowlistFile
{
    public const string FileName = "sms-allowlist.json";
    public const string TempSuffix = ".tmp";
    private static readonly object Gate = new();

    public static void Write(string dir, string json)
    {
        var path = Path.Combine(dir, FileName);
        lock (Gate)
        {
            var tmp = path + TempSuffix;
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
        }
    }

    /// <summary>The cached JSON, or null when there is none.</summary>
    public static string? Read(string dir)
    {
        var path = Path.Combine(dir, FileName);
        lock (Gate) return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <summary>Deletes the cache and a leftover temporary file (both, even if the first fails); throws if either remains.</summary>
    public static void Delete(string dir)
    {
        var path = Path.Combine(dir, FileName);
        lock (Gate)
        {
            Exception? first = null;
            foreach (var f in new[] { path + TempSuffix, path })
            {
                try { if (File.Exists(f)) File.Delete(f); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { first ??= ex; }
            }
            if (first is not null) throw new IOException("The SMS allowlist cache could not be deleted.", first);
        }
    }
}

/// <summary>W71: the persisted "Delete all data in progress" marker file (<c>wafra-purge.pending</c>), written atomically.</summary>
public static class PurgeMarkerFile
{
    public const string FileName = "wafra-purge.pending";

    public static string? Read(string dir)
    {
        var path = Path.Combine(dir, FileName);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    public static void Write(string dir, string text)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, FileName);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }

    public static void Clear(string dir)
    {
        var path = Path.Combine(dir, FileName);
        if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp");
        if (File.Exists(path)) File.Delete(path);
    }
}

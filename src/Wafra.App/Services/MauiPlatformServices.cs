using System.Text;
using Microsoft.Extensions.Logging;
using Wafra.UI.Services;

namespace Wafra.App.Services;

/// <summary>
/// MAUI implementation of the shared UI's host capabilities:
/// Share API (via a temp file in the cache dir), FilePicker, HapticFeedback and Launcher.
/// Every method is defensive: user cancellation or a missing capability never throws into the UI.
/// </summary>
public sealed class MauiPlatformServices(ILogger<MauiPlatformServices> logger) : IPlatformServices
{
    private static readonly FilePickerFileType TextFileTypes = new(new Dictionary<DevicePlatform, IEnumerable<string>>
    {
        // Android: MIME types. Some file managers label .json as octet-stream, so accept text/* and that too.
        [DevicePlatform.Android] = ["application/json", "text/*", "application/octet-stream"],
        // iOS / Mac Catalyst: UTTypes.
        [DevicePlatform.iOS] = ["public.json", "public.plain-text", "public.text", "public.data"],
        [DevicePlatform.MacCatalyst] = ["public.json", "public.plain-text", "public.text", "public.data"],
        // Windows: extensions.
        [DevicePlatform.WinUI] = [".json", ".txt", ".csv"],
    });

    public async Task ShareTextAsync(string text)
    {
        try { await Share.Default.RequestAsync(new ShareTextRequest { Text = text, Title = "Wafra" }); }
        catch (Exception ex) { logger.LogWarning(ex, "ShareTextAsync failed"); }
    }

    public async Task ShareFileAsync(string fileName, string content, string mime)
    {
        try
        {
            // The share target reads the file after this method returns, so it must live somewhere stable:
            // CacheDirectory is app-private, exposed to the share target only through MAUI's FileProvider,
            // and the OS may purge it later. A per-share sub-folder keeps the user-visible file name intact.
            var dir = Path.Combine(FileSystem.CacheDirectory, "share", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            CleanupOldShares(Path.Combine(FileSystem.CacheDirectory, "share"), keep: dir);

            var safeName = string.Concat(fileName.Split(Path.GetInvalidFileNameChars()));
            if (string.IsNullOrWhiteSpace(safeName)) safeName = "wafra.json";
            var path = Path.Combine(dir, safeName);
            await File.WriteAllTextAsync(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            await MainThread.InvokeOnMainThreadAsync(() => Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = safeName,
                File = new ShareFile(path, string.IsNullOrWhiteSpace(mime) ? "application/json" : mime),
            }));
        }
        catch (Exception ex)
        {
            // Contract: never throw into the UI (a share sheet closing or failing is not fatal).
            logger.LogWarning(ex, "ShareFileAsync failed");
        }
    }

    public async Task<string?> PickTextFileAsync()
    {
        try
        {
            var result = await MainThread.InvokeOnMainThreadAsync(() => FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Wafra",
                FileTypes = TextFileTypes,
            }));
            if (result is null) return null; // cancelled

            await using var stream = await result.OpenReadAsync();
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return await reader.ReadToEndAsync();
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (PermissionException ex)
        {
            logger.LogWarning(ex, "PickTextFileAsync: permission denied");
            return null;
        }
    }

    public void Haptic()
    {
        try
        {
            if (HapticFeedback.Default.IsSupported)
                HapticFeedback.Default.Perform(HapticFeedbackType.Click);
        }
        catch
        {
            // Haptics are best-effort (e.g. emulator, disabled in system settings).
        }
    }

    public async Task OpenUrlAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        // Only web and WhatsApp links are opened; never file:, javascript:, intent: etc.
        if (uri.Scheme is not ("https" or "http" or "whatsapp")) return;
        try
        {
            var opened = await MainThread.InvokeOnMainThreadAsync(() => Launcher.Default.TryOpenAsync(uri));
            if (!opened)
                await MainThread.InvokeOnMainThreadAsync(() => Browser.Default.OpenAsync(uri, BrowserLaunchMode.External));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "OpenUrlAsync failed for {Scheme}", uri.Scheme);
        }
    }

    private static void CleanupOldShares(string root, string keep)
    {
        try
        {
            foreach (var d in Directory.EnumerateDirectories(root))
            {
                if (d == keep) continue;
                if (Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddHours(-1))
                    Directory.Delete(d, recursive: true);
            }
        }
        catch
        {
            // Best-effort housekeeping only.
        }
    }
}

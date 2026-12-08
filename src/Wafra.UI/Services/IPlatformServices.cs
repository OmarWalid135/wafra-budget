namespace Wafra.UI.Services;

/// <summary>
/// Host-specific capabilities. Implemented by Wafra.App (MAUI: Share API, FilePicker, HapticFeedback, Launcher)
/// and Wafra.Web (WASM: download/Web Share, &lt;input type=file&gt;, navigator.vibrate, window.open).
/// The shared UI never references MAUI or browser APIs directly.
/// </summary>
public interface IPlatformServices
{
    /// <summary>Share or save a text file (household file, backup JSON, CSV). Must not throw on user cancel.</summary>
    Task ShareFileAsync(string fileName, string content, string mime);

    /// <summary>Let the user pick a text/JSON file; returns its content, or null when cancelled.</summary>
    Task<string?> PickTextFileAsync();

    /// <summary>Short haptic tick (keypad keys, chips). Must be cheap and never throw.</summary>
    void Haptic();

    /// <summary>Open an external URL (e.g. https://wa.me/... WhatsApp reminder) in the system browser/app.</summary>
    Task OpenUrlAsync(string url);
}

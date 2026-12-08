namespace Wafra.UI.Services;

/// <summary>
/// W19: result of <see cref="AppState.IngestSmsAsync(string?, string, System.DateTimeOffset, Wafra.Core.CaptureOrigin)"/>.
/// Saved: false only when a change could not be written (state rolled back, nothing shown). Status: Core's SmsIngestStatuses
/// value (pending, auto_added, duplicate, ignored_sender, ignored_unparsed) or AppState.SmsUnavailable. Notification: what the
/// host should post (only when Saved); UndoLink set for auto_added (the host may attach it to a verified "Undo" action that
/// calls AppState.UndoCaptureFromNotificationAsync).
/// </summary>
public sealed record SmsIngestOutcome(bool Saved, string Status,
    (int Id, string Title, string Body, string DeepLink, string? UndoLink)? Notification);

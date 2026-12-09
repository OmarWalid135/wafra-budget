using Microsoft.Extensions.Logging;
using Wafra.Core;

namespace Wafra.UI.Services;

/// <summary>
/// Bank SMS capture (SPEC C). <see cref="IngestSmsAsync"/> is also used HEADLESS by hosts (Android receiver with the app closed:
/// a fresh DI scope resolves AppState and calls it) so it loads the state itself and needs no renderer/JS/navigation.
/// The raw SMS text is only passed to Core's parser and never stored or logged.
/// </summary>
public sealed partial class AppState
{
    /// <summary>Last ingest result (in-app paste / wafra://sms), for the UI.</summary>
    public SmsIngestResult? LastSmsResult { get; private set; }

    /// <summary>The earlier capture a shared/pasted/link SMS matched (W35), for the UI/tests.</summary>
    public PendingCapture? LastDuplicateCapture { get; private set; }

    /// <summary>Status of <see cref="SmsIngestOutcome"/> when ingest could not run (not set up, recovery screen, empty
    /// body, or Core threw); the other values are Core's SmsIngestStatuses.</summary>
    public const string SmsUnavailable = "unavailable";

    /// <summary>
    /// W16/W19. Runs Core.IngestSms on the live state with an explicit <paramref name="origin"/> (only
    /// <see cref="CaptureOrigin.Receiver"/>, the Android SMS receiver, may auto-post; shared / pasted / link input always becomes
    /// a pending capture), persists it, and returns the persistence outcome:
    /// <list type="bullet">
    /// <item>Saved = true: the change is committed to the store, or nothing needed saving (ignored / duplicate / unavailable).</item>
    /// <item>Saved = false: the write failed. The in-memory state is rolled back to the last persisted one, no notification is
    /// returned and no success events (Saved, Changed) are raised, so nothing shows a capture that is not stored. The host
    /// may retry with the same SMS (the raw text is never kept by Wafra).</item>
    /// </list>
    /// Notification is set only when Saved and Core produced one (rendered with Loc in the current language). Headless-safe:
    /// loads the state itself, needs no renderer/JS/navigation.
    /// </summary>
    public Task<SmsIngestOutcome> IngestSmsAsync(string? sender, string body, DateTimeOffset receivedAt, CaptureOrigin origin) =>
        IngestSmsAsync(sender, body, receivedAt, origin, forceSeparate: false);

    /// <summary>W35: <paramref name="forceSeparate"/> = the user confirmed "This is a separate payment" for a duplicate text.</summary>
    public async Task<SmsIngestOutcome> IngestSmsAsync(string? sender, string body, DateTimeOffset receivedAt, CaptureOrigin origin, bool forceSeparate)
    {
        LastSmsResult = null;
        if (string.IsNullOrWhiteSpace(body)) return new(true, SmsUnavailable, null);
        if (!Ready) await InitializeAsync();
        if (RecoveryError is not null || !State.Settings.Onboarded) return new(true, SmsUnavailable, null);
        WafraState snapshot;
        var baseRev = _rev;
        var baseGen = _gen; // W70
        try { snapshot = WafraJson.Clone(State); }
        catch (Exception ex) { _logger?.LogWarning("IngestSms snapshot failed: {Type}", ex.GetType().Name); return new(true, SmsUnavailable, null); }
        var version = _version;
        SmsIngestResult res;
        try { res = Core.IngestSms(State, sender, body, receivedAt, origin, forceSeparate); }
        catch (Exception ex)
        {
            // never log the SMS text
            _logger?.LogWarning("IngestSms failed: {Type}", ex.GetType().Name);
            State = snapshot;
            return new(true, SmsUnavailable, null);
        }
        if (res.Changed)
        {
            _version++;
            if (!await WriteAsync(State, baseRev, baseGen))
            {
                // roll back: the UI must never show a capture that is not persisted. On a conflict (another writer, e.g. the
                // UI vs. the headless receiver) reload first, so the host's retry runs on the fresh stored state (W31).
                if (LastSaveFailure == SaveFailure.Conflict) await ReloadAsync();
                else if (_version == version + 1) State = snapshot;
                else await ReloadAsync();
                _version++;
                _logger?.LogWarning("IngestSms save failed: {Failure}", LastSaveFailure);
                return new(false, res.Status, null);
            }
            LastSmsResult = res;
            Saved?.Invoke();
            NotifyChanged();
        }
        else LastSmsResult = res;
        if (res.Notification is not { } n) return new(true, res.Status, null);
        var (title, text) = RenderNotification(n);
        var undo = res.Status == SmsIngestStatuses.AutoAdded && n.Params.TryGetValue("undoLink", out var u) ? u as string : null;
        return new(true, res.Status, (n.Id, title, text, n.DeepLink, undo));
    }

    /// <summary>Back-compat for hosts not yet passing an origin: userShared true → Shared, false → Receiver. Returns the old
    /// tuple (null when not saved or nothing to show). Prefer the CaptureOrigin overload.</summary>
    public async Task<(int Id, string Title, string Body, string DeepLink, string? UndoLink)?> IngestSmsAsync(string? sender, string body,
        DateTimeOffset receivedAt, bool userShared = false)
    {
        var o = await IngestSmsAsync(sender, body, receivedAt, userShared ? CaptureOrigin.Shared : CaptureOrigin.Receiver);
        return o.Saved ? o.Notification : null;
    }

    /// <summary>Number of captures waiting for review (Home card).</summary>
    public int PendingCaptureCount => Safe(() => WafraService.PendingCaptureInbox(State).Count, 0);

    /// <summary>wafra://sms?sender=..&amp;text=.. (iOS Shortcuts, share sheet) and "Paste SMS": ingest as user-shared, then show it.</summary>
    /// <summary>Sender names typed/shared with an SMS whose sender is not in the allowlist (Core stores those captures as
    /// "unknown"), by capture id: lets the "Next time" prompt offer to add the sender. In memory only; never the message.</summary>
    private readonly Dictionary<string, string> _sharedSenders = new();

    /// <summary>The typed sender of a shared capture that is not mapped yet (null when none or already in the allowlist).</summary>
    public string? UnmappedSharedSender(PendingCapture c)
    {
        if (c.SenderRef is not null || !_sharedSenders.TryGetValue(c.Id, out var snd)) return null;
        var n = WafraService.NormalizeSender(snd);
        return n.Length == 0 || n == WafraService.UnknownSender || State.SmsSenders.Any(x => !x.Deleted && WafraService.NormalizeSender(x.SenderId) == n) ? null : snd;
    }

    /// <summary>Wallet for an SMS capture: the mapped sender's wallet, else the first bank wallet, else the default.</summary>
    public string? CaptureWalletId(PendingCapture c) =>
        WalletById(c.WalletId) is { Archived: false } ? c.WalletId
            : ActiveWallets.FirstOrDefault(w => w.Kind == WalletKind.Bank)?.Id ?? DefaultWalletId;

    /// <summary>
    /// In-app / user-provided SMS: "Paste SMS" (Pasted), wafra://sms (Link), the host's share target (Shared). W16: never
    /// auto-added; the capture opens as a PREVIEW in QuickAdd's approve mode and is only booked when the user presses Save.
    /// </summary>
    public async Task<SmsIngestResult?> IngestSharedSmsAsync(string? sender, string text, CaptureOrigin origin = CaptureOrigin.Shared,
        bool forceSeparate = false)
    {
        if (origin == CaptureOrigin.Receiver) origin = CaptureOrigin.Shared; // user input can never auto-post
        var outcome = await IngestSmsAsync(sender, text, Core.Clock.Now, origin, forceSeparate);
        if (!outcome.Saved) { _platform.Haptic(); _toast.Error(_loc["sms_save_failed"]); return null; }
        var res = LastSmsResult;
        if (res is null) { ShowError("sms_unreadable"); return null; }
        switch (res.Status)
        {
            case SmsIngestStatuses.Pending when res.Capture is not null:
                if (!string.IsNullOrWhiteSpace(sender) && res.Capture.SenderRef is null) _sharedSenders[res.Capture.Id] = sender.Trim();
                _ui.OpenCapture(res.Capture.Id);
                break;
            case SmsIngestStatuses.AutoAdded:
                NavigateRequested?.Invoke("captures"); // Core never auto-adds non-receiver input; defensive: no Undo toast here
                break;
            case SmsIngestStatuses.Duplicate when res.ExistingCapture is { } prev:
                // W35: show the earlier capture; two genuine identical payments are possible → let the user say so. The text
                // only lives in this toast action's closure (memory), never stored.
                LastDuplicateCapture = prev;
                _toast.Show(_loc.T("sms_duplicate_of", ("d", _loc.DateShort(DateOnly.FromDateTime(prev.OccurredAt.DateTime))),
                        ("a", _loc.MoneyIn(prev.Amount, prev.Currency)), ("m", string.IsNullOrEmpty(prev.Merchant) ? "—" : prev.Merchant)),
                    ToastKind.Info, new ToastAction(_loc["sms_separate_payment"], () => IngestSharedSmsAsync(sender, text, origin, forceSeparate: true)));
                break;
            case SmsIngestStatuses.Duplicate:
                _toast.Show(_loc["sms_duplicate"]);
                break;
            default:
                _platform.Haptic();
                _toast.Error(_loc["sms_unreadable"], new ToastAction(_loc["sms_add_manually"], () => { _ui.OpenKeypad(); return Task.CompletedTask; }));
                break;
        }
        return res;
    }

    /// <summary>Undo from the host's own notification action button (the host verifies the action came from the notification
    /// it posted). Undoes directly, like the in-app toast's Undo.</summary>
    public async Task UndoCaptureFromNotificationAsync(string txId)
    {
        if (!Ready) await InitializeAsync();
        if (RecoveryError is not null) return;
        await UndoCaptureAsync(txId);
    }

    /// <summary>The auto-added SMS transaction an undo link points at (null when gone / not from an SMS).</summary>
    public Tx? UndoableCaptureTx(string txId) =>
        WafraService.Find(State.Tx, txId) is { Deleted: false, Source: TxSources.Sms } t && !string.IsNullOrEmpty(t.CaptureId) ? t : null;

    private void OpenUndoCaptureConfirm(string txId)
    {
        if (UndoableCaptureTx(txId) is null)
        {
            _toast.Show(_loc["capture_already_done"]);
            NavigateRequested?.Invoke("captures");
            return;
        }
        _ = _ui.CloseTopSheetAsync();
        _ui.RequestUndoCapture(txId);
    }

    /// <summary>Undo of an auto-added capture: the in-app toast, the confirmation sheet, or a verified notification action.</summary>
    public async Task UndoCaptureAsync(string txId)
    {
        PendingCapture? cap = null;
        var r = await ActAsync(s =>
        {
            cap = Core.UndoAutoCapture(s, txId);
            if (cap is null) throw new DomainException(ErrorCodes.NotFound);
        }, _loc["sms_undone"]);
        if (r != ActResult.Rejected && cap is not null) NavigateRequested?.Invoke("captures");
    }

    /// <summary>Opens a capture in the keypad (wafra://capture/&lt;id&gt;); already handled → inbox with a note.</summary>
    public void OpenCaptureLink(string id)
    {
        var cap = WafraService.Find(State.PendingCaptures, id);
        if (cap is null || cap.Status != CaptureStatus.Pending)
        {
            _toast.Show(_loc["capture_already_done"]);
            NavigateRequested?.Invoke("captures");
            return;
        }
        _ = _ui.CloseTopSheetAsync();
        _ui.OpenCapture(id);
    }
}

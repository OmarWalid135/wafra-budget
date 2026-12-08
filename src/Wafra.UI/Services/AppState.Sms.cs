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

    /// <summary>
    /// Runs Core.IngestSms on the live state, saves through the normal path, renders the notification with Loc (current language)
    /// and returns it; null when there is nothing to show (ignored / duplicate / notifications off / not set up).
    /// </summary>
    public async Task<(int Id, string Title, string Body, string DeepLink, string? UndoLink)?> IngestSmsAsync(string? sender, string body, DateTimeOffset receivedAt,
        bool userShared = false)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        if (!Ready) await InitializeAsync();
        if (RecoveryError is not null || !State.Settings.Onboarded) return null;
        SmsIngestResult res;
        try { res = Core.IngestSms(State, sender, body, receivedAt, userShared); }
        catch (Exception ex)
        {
            // never log the SMS text
            _logger?.LogWarning("IngestSms failed: {Type}", ex.GetType().Name);
            return null;
        }
        LastSmsResult = res;
        if (res.Changed)
        {
            _version++;
            await SaveAsync();
            NotifyChanged();
        }
        if (res.Notification is not { } n) return null;
        var (title, text) = RenderNotification(n);
        var undo = res.Status == SmsIngestStatuses.AutoAdded && n.Params.TryGetValue("undoLink", out var u) ? u as string : null;
        return (n.Id, title, text, n.DeepLink, undo);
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

    public async Task<SmsIngestResult?> IngestSharedSmsAsync(string? sender, string text)
    {
        await IngestSmsAsync(sender, text, Core.Clock.Now, userShared: true);
        var res = LastSmsResult;
        if (res is null) { ShowError("sms_unreadable"); return null; }
        switch (res.Status)
        {
            case SmsIngestStatuses.Pending when res.Capture is not null:
                if (!string.IsNullOrWhiteSpace(sender) && res.Capture.SenderRef is null) _sharedSenders[res.Capture.Id] = sender.Trim();
                _ui.OpenCapture(res.Capture.Id);
                break;
            case SmsIngestStatuses.AutoAdded when res.AutoTx is not null:
                var txId = res.AutoTx.Id;
                ToastIfSaved(_loc.T("sms_auto_added", ("a", _loc.Money(res.AutoTx.Amount)), ("c", CatName(res.AutoTx.CatId))),
                    action: new ToastAction(_loc["undo"], () => UndoCaptureAsync(txId)));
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

    /// <summary>Undo of an auto-added capture (notification action wafra://undo-capture/&lt;txId&gt; or the toast).</summary>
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

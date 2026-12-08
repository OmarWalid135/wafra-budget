namespace Wafra.UI.Services;

/// <summary>Requests to open the Quick Add keypad (new, edit an existing tx, or start as a transfer).</summary>
public sealed record KeypadRequest(string? EditTxId = null, string? Type = null, string? CaptureId = null);

/// <summary>
/// Pure UI state shared across pages: the selected month, transaction filters, the open sheet stack
/// (Escape / back closes the top one), and the Quick Add keypad request. No domain data here.
/// </summary>
public sealed class UiState
{
    private readonly List<Func<Task>> _sheetClosers = [];

    public event Action? Changed;
    public event Action<KeypadRequest>? KeypadRequested;

    /// <summary>First day of the month shown on Home / Transactions / Insights. Set by AppState on start.</summary>
    public DateOnly Month { get; set; }

    public string FilterCat { get; set; } = "all";
    public string FilterWallet { get; set; } = "all";
    public string FilterMember { get; set; } = "all";

    public bool KeypadOpen { get; internal set; }
    public bool AnySheetOpen => _sheetClosers.Count > 0 || KeypadOpen;

    public void OpenKeypad(string? editTxId = null, string? type = null) => KeypadRequested?.Invoke(new KeypadRequest(editTxId, type));

    /// <summary>Opens the keypad prefilled from a pending bank-SMS capture ("approve capture" mode).</summary>
    public void OpenCapture(string captureId) => KeypadRequested?.Invoke(new KeypadRequest(null, null, captureId));

    public void SetKeypadOpen(bool open)
    {
        if (KeypadOpen == open) return;
        KeypadOpen = open;
        Changed?.Invoke();
    }

    public void PushSheet(Func<Task> close)
    {
        _sheetClosers.Add(close);
        Changed?.Invoke();
    }

    public void PopSheet(Func<Task> close)
    {
        if (_sheetClosers.Remove(close)) Changed?.Invoke();
    }

    /// <summary>Closes the top-most generic sheet. Returns false when none is open.</summary>
    public async Task<bool> CloseTopSheetAsync()
    {
        if (_sheetClosers.Count == 0) return false;
        await _sheetClosers[^1]();
        return true;
    }

    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>W24: an external wafra://undo-capture/&lt;txId&gt; link asks for confirmation (UndoCaptureConfirm) instead of
    /// undoing directly. null = no confirmation shown.</summary>
    public string? UndoCaptureTxId { get; private set; }

    public void RequestUndoCapture(string? txId)
    {
        UndoCaptureTxId = txId;
        Changed?.Invoke();
    }

    /// <summary>Guided tour (coach marks) currently shown.</summary>
    public bool TourActive { get; private set; }

    public void StartTour()
    {
        TourActive = true;
        Changed?.Invoke();
    }

    public void EndTour()
    {
        if (!TourActive) return;
        TourActive = false;
        Changed?.Invoke();
    }

    /// <summary>Hardware keyboard keys mapped by wafra.js ('0'-'9', '.', '+', '-', '*', '/', 'back', 'clear', '=', 'save', 'escape').</summary>
    public event Func<string, Task>? HardwareKey;

    public Task RaiseHardwareKeyAsync(string key) => HardwareKey?.Invoke(key) ?? Task.CompletedTask;
}

namespace Wafra.UI.Services;

public enum ToastKind { Info, Error, Celebrate }

public sealed record ToastAction(string Label, Func<Task> Run);

public sealed class ToastItem
{
    public long Id { get; init; }
    public required string Message { get; init; }
    public ToastKind Kind { get; init; }
    public ToastAction? Action { get; init; }
    public bool Leaving { get; set; }
    public bool Done { get; set; }
}

/// <summary>In-app toasts (never alert/confirm). Max 3 visible; actions (Undo/Retry/Unlock) keep a toast longer.</summary>
public sealed class ToastService
{
    private readonly List<ToastItem> _items = [];
    private long _seq;

    public IReadOnlyList<ToastItem> Items => _items;
    public event Action? Changed;

    public void Show(string message, ToastKind kind = ToastKind.Info, ToastAction? action = null)
    {
        var item = new ToastItem { Id = ++_seq, Message = message, Kind = kind, Action = action };
        while (_items.Count >= 3) _items.RemoveAt(0);
        _items.Add(item);
        Changed?.Invoke();
        var ms = action is not null ? 6500 : kind == ToastKind.Error ? 5000 : 3000;
        _ = DismissLater(item, ms);
    }

    public void Error(string message, ToastAction? action = null) => Show(message, ToastKind.Error, action);

    private async Task DismissLater(ToastItem item, int ms)
    {
        try { await Task.Delay(ms); } catch { /* ignore */ }
        await Dismiss(item);
    }

    public async Task Dismiss(ToastItem item)
    {
        if (item.Leaving || !_items.Contains(item)) return;
        item.Leaving = true;
        Changed?.Invoke();
        try { await Task.Delay(160); } catch { /* ignore */ }
        _items.Remove(item);
        Changed?.Invoke();
    }

    public async Task RunAction(ToastItem item)
    {
        if (item.Done || item.Action is null) return;
        item.Done = true;
        _ = Dismiss(item);
        await item.Action.Run();
    }
}

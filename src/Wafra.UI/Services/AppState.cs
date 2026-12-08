using Wafra.Core;

namespace Wafra.UI.Services;

/// <summary>
/// Owns the in-memory <see cref="WafraState"/>: loads it through <see cref="IWafraStore"/>, runs Migrate +
/// PostDueRecurring on start and on resume, and saves after every mutation. A failed save shows an error
/// toast with Retry and KEEPS the in-memory state (never a success toast in that case).
/// Raises <see cref="Changed"/> so the layout re-renders.
/// </summary>
public sealed partial class AppState
{
    private readonly IWafraStore _store;
    private readonly Loc _loc;
    private readonly ToastService _toast;
    private readonly UiState _ui;
    private readonly IPlatformServices _platform;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private Task? _initTask;

    public AppState(IWafraStore store, WafraService core, Loc loc, ToastService toast, UiState ui, IPlatformServices platform)
    {
        _store = store;
        Core = core;
        _loc = loc;
        _toast = toast;
        _ui = ui;
        _platform = platform;
        State = WafraService.DefaultState("ar");
        Today = core.Clock.Today;
        _ui.Month = MonthStart(Today);
    }

    /// <summary>The domain service (instance methods mutate; static ones are called as WafraService.X).</summary>
    public WafraService Core { get; }

    public WafraState State { get; private set; }

    /// <summary>True once the stored state was loaded (or a fresh one created).</summary>
    public bool Ready { get; private set; }

    /// <summary>Set when stored data exists but could not be read; the UI shows the recovery screen.</summary>
    public string? RecoveryError { get; private set; }

    /// <summary>Local calendar date (refreshed on resume).</summary>
    public DateOnly Today { get; private set; }

    /// <summary>Result of the most recent save (success toasts are only shown when true).</summary>
    public bool LastSaveOk { get; private set; } = true;

    public event Action? Changed;

    public void NotifyChanged()
    {
        SyncLoc();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ lifecycle
    /// <summary>Loads state once (idempotent): Migrate + PostDueRecurring, toast when items were auto-posted.</summary>
    public Task InitializeAsync() => _initTask ??= InitCoreAsync();

    private async Task InitCoreAsync()
    {
        Today = Core.Clock.Today;
        WafraState? loaded = null;
        try
        {
            loaded = await _store.LoadAsync();
        }
        catch (Exception ex)
        {
            // Never silently reset: the recovery screen offers restore-from-backup / start fresh.
            RecoveryError = string.IsNullOrEmpty(ex.Message) ? "load" : ex.Message;
        }
        try
        {
            State = WafraService.Migrate(loaded ?? WafraService.DefaultState("ar"));
        }
        catch (Exception ex)
        {
            RecoveryError ??= string.IsNullOrEmpty(ex.Message) ? "migrate" : ex.Message;
            State = WafraService.DefaultState("ar");
        }
        _ui.Month = MonthStart(Today);
        Ready = true;
        SyncLoc();

        if (RecoveryError is null && State.Settings.Onboarded)
        {
            var posted = PostDue();
            if (posted > 0 && await SaveAsync()) _toast.Show(_loc.T("recurring_posted", ("n", posted)));
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Call when the app returns to the foreground (MAUI Window.Resumed; the browser's visibilitychange is wired
    /// automatically by MainLayout). Refreshes "today", migrates and posts due recurring items.
    /// </summary>
    public async Task ResumeAsync()
    {
        if (!Ready || RecoveryError is not null) return;
        var now = Core.Clock.Today;
        if (now != Today)
        {
            if (_ui.Month == MonthStart(Today)) _ui.Month = MonthStart(now);
            Today = now;
        }
        if (State.Settings.Onboarded)
        {
            State = WafraService.Migrate(State);
            var posted = PostDue();
            if (posted > 0 && await SaveAsync()) _toast.Show(_loc.T("recurring_posted", ("n", posted)));
        }
        NotifyChanged();
    }

    private int PostDue()
    {
        try { return Core.PostDueRecurring(State, Today).Count; }
        catch (DomainException e) { ShowError(e); return 0; }
    }

    private void SyncLoc()
    {
        _loc.Lang = State.Settings.Lang;
        _loc.Currency = State.Settings.Currency;
    }

    // ------------------------------------------------------------------ persistence
    /// <summary>Writes the state. On failure: error toast with Retry, in-memory state kept. Returns success.</summary>
    public async Task<bool> SaveAsync()
    {
        await _saveLock.WaitAsync();
        try
        {
            await _store.SaveAsync(State);
            LastSaveOk = true;
            return true;
        }
        catch (Exception)
        {
            LastSaveOk = false;
            _toast.Error(_loc["err_storage"], new ToastAction(_loc["retry"], async () =>
            {
                if (await SaveAsync()) _toast.Show(_loc["saved"]);
            }));
            return false;
        }
        finally
        {
            _saveLock.Release();
        }
    }

    /// <summary>
    /// Runs a mutation (Core call) on the live state, then saves and re-renders.
    /// Domain errors → error toast, nothing changed, returns false.
    /// Returns true when the change was APPLIED (even if the save failed: the state is kept in memory and an
    /// error toast with Retry is shown). <paramref name="okMsg"/> is only toasted when the save succeeded.
    /// </summary>
    public async Task<bool> ActAsync(Action<WafraState> mutate, string? okMsg = null, ToastAction? undo = null, ToastKind kind = ToastKind.Info)
    {
        try { mutate(State); }
        catch (DomainException e) { ShowError(e); return false; }
        catch (FormatException) { ShowError("err_amount"); return false; }
        catch (OverflowException) { ShowError("err_amount"); return false; }
        catch (Exception) { ShowError("err_generic"); NotifyChanged(); return false; }
        var ok = await SaveAsync();
        NotifyChanged();
        if (ok && okMsg is not null) _toast.Show(okMsg, kind, undo);
        return true;
    }

    /// <summary>Overload for Core calls that return a value (ignored).</summary>
    public Task<bool> ActAsync<T>(Func<WafraState, T> mutate, string? okMsg = null, ToastAction? undo = null, ToastKind kind = ToastKind.Info) =>
        ActAsync(s => { _ = mutate(s); }, okMsg, undo, kind);

    /// <summary>Shows a success toast only if the last save succeeded (never a success toast after a failed save).</summary>
    public void ToastIfSaved(string msg, ToastKind kind = ToastKind.Info, ToastAction? action = null)
    {
        if (LastSaveOk) _toast.Show(msg, kind, action);
    }

    /// <summary>
    /// Runs a whole-state operation (import, household merge, demo, onboarding) on a deep copy and swaps it in
    /// only when it succeeds AND is saved, so nothing is ever half-applied. Returns default on failure.
    /// </summary>
    public async Task<T?> OnCopyAsync<T>(Func<WafraState, T> op)
    {
        WafraState draft;
        try { draft = WafraJson.Clone(State); }
        catch (Exception) { ShowError("err_generic"); return default; }
        T result;
        try { result = op(draft); }
        catch (DomainException e) { ShowError(e); return default; }
        catch (Exception) { ShowError("err_generic"); return default; } // the live state is untouched
        var before = State;
        State = draft;
        if (!await SaveAsync()) { State = before; NotifyChanged(); return default; }
        NotifyChanged();
        return result;
    }

    // ------------------------------------------------------------------ errors
    public void ShowError(DomainException e) => ShowError(e.Code);

    public void ShowError(string? code)
    {
        _platform.Haptic();
        var msg = code is not null && _loc.Has(code) ? _loc[code] : _loc["err_generic"] + (code is null ? "" : $" ({code})");
        ToastAction? action = code == "err_pro_required"
            ? new ToastAction(_loc["unlock_pro"], () => { GoProRequested?.Invoke(); return Task.CompletedTask; })
            : null;
        _toast.Error(msg, action);
    }

    /// <summary>Raised by the "Unlock Pro" toast action; the layout navigates to More → Pro.</summary>
    public event Action? GoProRequested;

    // ------------------------------------------------------------------ helpers
    public static DateOnly MonthStart(DateOnly d) => new(d.Year, d.Month, 1);
}

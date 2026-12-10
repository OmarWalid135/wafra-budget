using Microsoft.Extensions.Logging;
using Wafra.Core;

namespace Wafra.UI.Services;

/// <summary>
/// Owns the in-memory <see cref="WafraState"/>: loads it through <see cref="IWafraStore"/>, runs Migrate +
/// CatchUpRecurring on start and on resume (saved whenever StateChanged), and saves after every mutation. A failed save shows an error
/// toast with Retry and KEEPS the in-memory state (never a success toast in that case).
/// Raises <see cref="Changed"/> so the layout re-renders.
/// </summary>
/// <summary>Outcome of a mutation: rejected (nothing changed), applied in memory but not persisted, or saved.</summary>
public enum ActResult { Rejected, AppliedNotSaved, Saved }

/// <summary>Why a write failed: I/O (quota, blocked; Retry), Conflict (another tab saved; reload), ReadOnly (recovery).</summary>
public enum SaveFailure { Io, Conflict, ReadOnly }

public sealed partial class AppState : IDisposable
{
    private readonly IWafraStore _store;
    private readonly Loc _loc;
    private readonly ToastService _toast;
    private readonly UiState _ui;
    private readonly IPlatformServices _platform;
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    /// <summary>W31: store revision of the snapshot <see cref="State"/> was installed from (0 = nothing stored yet). Always
    /// set together with State (same snapshot, inside <see cref="_saveLock"/>), passed to every save as the expected revision,
    /// and replaced by the revision the store returns. Never taken from the store's own bookkeeping.</summary>
    private long _rev;
    /// <summary>W70: generation of the ledger <see cref="State"/> belongs to; set and passed exactly like <see cref="_rev"/>.
    /// A new ledger (first run, Delete all data, Recovery) gets a new one, so a snapshot of a deleted ledger can never be
    /// saved over the new ledger even though revisions restart at 1.</summary>
    private string _gen = StoreGeneration.New();
    private readonly IDeviceDataPurge? _purge;
    private Task? _initTask;

    public AppState(IWafraStore store, WafraService core, Loc loc, ToastService toast, UiState ui, IPlatformServices platform,
        INotificationService? notifications = null,
        Microsoft.Extensions.Logging.ILogger<AppState>? logger = null,
        IDeviceDataPurge? purge = null)
    {
        _purge = purge;
        _notifications = notifications ?? new NoOpNotificationService();
        _logger = logger;
        Saved += ScheduleNotifications;
        _store = store;
        Core = core;
        _loc = loc;
        _toast = toast;
        _ui = ui;
        _platform = platform;
        if (store is IWafraStoreEvents ev) ev.ExternalChange += OnExternalChange;
        // NOTE: no ctor dependency may need the WebView/JS/navigation: hosts also resolve AppState headless
        // (fresh DI scope, app closed) to call IngestSmsAsync.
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

    /// <summary>The stored data comes from a newer app version: no restore / start-fresh (that would overwrite it).</summary>
    public bool RecoveryIsNewerVersion => RecoveryError == ErrorCodes.NewerVersion;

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
    /// <summary>Loads state once (idempotent): Migrate + CatchUpRecurring (saved on StateChanged), toast when items were auto-posted.</summary>
    public Task InitializeAsync() => _initTask ??= InitCoreAsync();

    private async Task InitCoreAsync()
    {
        Today = Core.Clock.Today;
        WafraState? loaded = null;
        long loadedRev = 0;
        string? loadedGen = null;
        // W71: finish an interrupted Delete all data BEFORE the ledger is read (never throws).
        if (_purge is not null)
        {
            try { CleanupPending = await _purge.ResumePendingAsync(); }
            catch (Exception ex) { _logger?.LogWarning("Resuming Delete all data failed: {Type}", ex.GetType().Name); }
        }
        // W31: load + install State and its revision together, under the save lock
        await _saveLock.WaitAsync();
        try
        {
        try
        {
            var snap = await _store.LoadAsync();
            loaded = snap?.State;
            loadedRev = snap?.Revision ?? 0;
            loadedGen = snap?.Generation;
        }
        catch (Exception ex)
        {
            // Never silently reset: the recovery screen offers restore-from-backup / start fresh.
            RecoveryError = ex is StoreReadOnlyException && ex.Message.Contains("newer app version", StringComparison.OrdinalIgnoreCase)
                ? ErrorCodes.NewerVersion
                : string.IsNullOrEmpty(ex.Message) ? "load" : ex.Message;
        }
        try
        {
            State = WafraService.Migrate(loaded ?? WafraService.DefaultState("ar"));
            _rev = loadedRev;
            _gen = loadedGen ?? StoreGeneration.New();
        }
        catch (DomainException ex) when (ex.Code == ErrorCodes.NewerVersion)
        {
            // W08: written by a newer app. Never touch or overwrite it: the recovery screen only says "update the app".
            RecoveryError ??= ErrorCodes.NewerVersion;
            State = WafraService.DefaultState(loaded?.Settings?.Lang == "en" ? "en" : "ar");
            _rev = loadedRev;
            _gen = loadedGen ?? StoreGeneration.New();
        }
        catch (Exception ex)
        {
            RecoveryError ??= string.IsNullOrEmpty(ex.Message) ? "migrate" : ex.Message;
            State = WafraService.DefaultState("ar");
            _rev = loadedRev;
            _gen = loadedGen ?? StoreGeneration.New();
        }
        }
        finally { _saveLock.Release(); }
        _ui.Month = MonthStart(Today);
        Ready = true;
        SyncLoc();

        if (RecoveryError is null && State.Settings.Onboarded)
        {
            await CatchUpAsync();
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
            var migrated = WafraService.Migrate(State);
            if (!ReferenceEquals(migrated, State)) { State = migrated; _version++; }
            await CatchUpAsync();
        }
        ScheduleNotifications();
        NotifyChanged();
        Resumed?.Invoke();
    }

    /// <summary>W28: posts due recurring items and saves whenever Core reports StateChanged (a posting, an advanced schedule
    /// cursor or an auto-pause), not only when something was posted. The "posted" toast still needs a posting.</summary>
    private async Task CatchUpAsync()
    {
        CatchUpResult r;
        try { r = Core.CatchUpRecurring(State, Today); }
        catch (DomainException e) { ShowError(e); return; }
        if (!r.StateChanged) return;
        _version++;
        if (await SaveAsync() && r.Posted.Count > 0) _toast.Show(_loc.T("recurring_posted", ("n", r.Posted.Count)));
    }

    private void SyncLoc()
    {
        _loc.Lang = State.Settings.Lang;
        _loc.Currency = State.Settings.Currency;
    }

    // ------------------------------------------------------------------ persistence
    /// <summary>Bumped whenever the live state changes; a pending draft (import/merge/demo/...) is only committed by
    /// Retry if nothing changed since it was built, so a Retry can never overwrite newer edits.</summary>
    private long _version;

    /// <summary>Raised after every successful write of the live state (used by QuickAdd to finish a pending save).</summary>
    public event Action? Saved;

    /// <summary>Writes the LIVE state. On failure: error toast with Retry (re-saves the live state, which contains the
    /// change), in-memory state kept. Returns success.</summary>
    public Task<bool> SaveAsync() => SaveAsync(toastOnFail: true);

    public async Task<bool> SaveAsync(bool toastOnFail)
    {
        // the revision is captured with the state object NOW: if a reload swaps both while this waits for the lock, the
        // write is refused as a conflict instead of saving the old object over the newer stored data (W31)
        if (await WriteAsync(State, _rev, _gen)) { Saved?.Invoke(); return true; }
        if (toastOnFail) ShowSaveError();
        return false;
    }

    /// <summary>Why the last write failed (null = it succeeded).</summary>
    public SaveFailure? LastSaveFailure { get; private set; }

    /// <summary>"Could not save" toast. I/O error: Retry re-saves the live state. Conflict (another tab saved):
    /// "Updated in another tab", tap to reload. Read-only store: the recovery screen is shown instead.</summary>
    public void ShowSaveError()
    {
        if (LastSaveFailure == SaveFailure.ReadOnly) { NotifyChanged(); return; }
        _platform.Haptic();
        if (LastSaveFailure == SaveFailure.Conflict)
        {
            _toast.Error(_loc["store_conflict"], new ToastAction(_loc["reload"], ReloadAsync));
            return;
        }
        _toast.Error(_loc["err_storage"], new ToastAction(_loc["retry"], async () =>
        {
            if (await SaveAsync()) _toast.Show(_loc["saved"]);
            NotifyChanged();
        }));
    }

    /// <summary>Reloads the stored state (another tab/process changed it) and re-renders. Unsaved in-memory edits of
    /// this tab are replaced by the stored data (QuickAdd keeps its own pending entry and re-adds it on Save/Retry).</summary>
    public async Task ReloadAsync()
    {
        if (!Ready) return;
        // W31: load + install under the save lock, so no write can interleave and the revision always matches the
        // snapshot it came from
        await _saveLock.WaitAsync();
        try
        {
            StoreSnapshot? snap;
            try { snap = await _store.LoadAsync(); }
            catch (Exception ex) { RecoveryError = string.IsNullOrEmpty(ex.Message) ? "load" : ex.Message; NotifyChanged(); return; }
            if (snap?.State is not { } loaded)
            {
                // W70/W72: the ledger was deleted elsewhere (another tab's Delete all data / recovery). Never keep showing
                // (or saving) the deleted data: show a fresh, unsaved ledger. Its first save is a first-run save.
                if (_rev == 0) return;
                var lang = Lang;
                var fresh = WafraService.Migrate(WafraService.DefaultState(lang));
                fresh.Settings.Lang = lang;
                State = fresh;
                _rev = 0;
                _gen = StoreGeneration.New();
            }
            else if (CleanupPending && _rev == 0 && snap.Generation != _gen)
            {
                // W71: Delete all data is still finishing and the stored ledger is not the fresh one: it is the old
                // ledger whose deletion is pending (removed on the next start). Never bring it back.
                return;
            }
            else
            {
                try { loaded = WafraService.Migrate(loaded); }
                catch (DomainException ex) when (ex.Code == ErrorCodes.NewerVersion) { RecoveryError = ErrorCodes.NewerVersion; NotifyChanged(); return; }
                State = loaded;
                _rev = snap.Revision;
                _gen = snap.Generation;
            }
        }
        finally { _saveLock.Release(); }
        _version++;
        LastSaveOk = true;
        LastSaveFailure = null;
        if (RecoveryError != ErrorCodes.NewerVersion) RecoveryError = null;
        NotifyChanged();
    }

    private void OnExternalChange() => _ = ReloadAsync();

    /// <summary>Writes <paramref name="s"/> with compare-and-swap on <paramref name="expectedRev"/> (the revision of the
    /// snapshot s was built from). A reload since then (other revision installed) → refused as a conflict without writing;
    /// a store conflict → never retried with the same revision (the caller reloads / shows the conflict UX).</summary>
    private async Task<bool> WriteAsync(WafraState s, long expectedRev, string expectedGen)
    {
        await _saveLock.WaitAsync();
        try
        {
            if (expectedRev != _rev || expectedGen != _gen) throw new StoreConflictException("state reloaded since this change was made");
            _rev = await _store.SaveAsync(s, expectedRev, expectedGen);
            LastSaveOk = true;
            LastSaveFailure = null;
            return true;
        }
        catch (StoreConflictException)
        {
            LastSaveOk = false;
            LastSaveFailure = SaveFailure.Conflict;
            return false;
        }
        catch (StoreReadOnlyException ex)
        {
            LastSaveOk = false;
            LastSaveFailure = SaveFailure.ReadOnly;
            RecoveryError ??= string.IsNullOrEmpty(ex.Message) ? "readonly" : ex.Message; // MainLayout shows Recovery
            return false;
        }
        catch (Exception)
        {
            LastSaveOk = false;
            LastSaveFailure = SaveFailure.Io;
            return false;
        }
        finally
        {
            _saveLock.Release();
        }
    }

    /// <summary>
    /// Runs a mutation (Core call) on the live state, then saves and re-renders.
    /// <list type="bullet">
    /// <item><see cref="ActResult.Rejected"/>: domain/validation error toasted, nothing changed.</item>
    /// <item><see cref="ActResult.AppliedNotSaved"/>: the change is in memory but the write failed (error toast with
    /// Retry unless <paramref name="toastOnSaveFail"/> is false). No success toast.</item>
    /// <item><see cref="ActResult.Saved"/>: applied and persisted; <paramref name="okMsg"/> is toasted.</item>
    /// </list>
    /// </summary>
    public async Task<ActResult> ActAsync(Action<WafraState> mutate, string? okMsg = null, ToastAction? undo = null,
        ToastKind kind = ToastKind.Info, bool toastOnSaveFail = true)
    {
        try { mutate(State); }
        catch (DomainException e) { ShowError(e); return ActResult.Rejected; }
        catch (FormatException) { ShowError("err_amount"); return ActResult.Rejected; }
        catch (OverflowException) { ShowError("err_amount"); return ActResult.Rejected; }
        catch (Exception) { ShowError("err_generic"); NotifyChanged(); return ActResult.Rejected; }
        _version++;
        var ok = await SaveAsync(toastOnSaveFail);
        NotifyChanged();
        if (!ok) return ActResult.AppliedNotSaved;
        if (okMsg is not null) _toast.Show(okMsg, kind, undo);
        return ActResult.Saved;
    }

    /// <summary>Overload for Core calls that return a value (ignored).</summary>
    public Task<ActResult> ActAsync<T>(Func<WafraState, T> mutate, string? okMsg = null, ToastAction? undo = null,
        ToastKind kind = ToastKind.Info, bool toastOnSaveFail = true) =>
        ActAsync(s => { _ = mutate(s); }, okMsg, undo, kind, toastOnSaveFail);

    /// <summary>Shows a success toast only if the last save succeeded (never a success toast after a failed save).</summary>
    public void ToastIfSaved(string msg, ToastKind kind = ToastKind.Info, ToastAction? action = null)
    {
        if (LastSaveOk) _toast.Show(msg, kind, action);
    }

    /// <summary>
    /// Whole-state operation (import, household merge, demo, onboarding): runs <paramref name="op"/> on a deep copy
    /// (the DRAFT). The draft replaces the live state only after it was saved, so nothing is ever half-applied.
    /// If the write fails the live state stays untouched, the validated draft is kept, and the error toast's Retry
    /// saves THAT draft (never the old state) and swaps it in. <paramref name="onCommitted"/> runs once the draft is
    /// live (immediately or after a successful Retry), e.g. for the success toast / navigation.
    /// </summary>
    public async Task<ActResult> OnCopyAsync<T>(Func<WafraState, T> op, Func<T, Task>? onCommitted = null)
    {
        WafraState draft;
        var baseRev = _rev; // W31: the draft is based on this revision
        var baseGen = _gen; // W70: ... of this ledger
        try { draft = WafraJson.Clone(State); }
        catch (Exception) { ShowError("err_generic"); return ActResult.Rejected; }
        T result;
        try { result = op(draft); }
        catch (DomainException e) { ShowError(e); return ActResult.Rejected; }
        catch (FormatException) { ShowError("err_amount"); return ActResult.Rejected; }
        catch (OverflowException) { ShowError("err_amount"); return ActResult.Rejected; }
        catch (Exception) { ShowError("err_generic"); return ActResult.Rejected; } // the live state is untouched
        return await CommitDraftAsync(draft, onCommitted is null ? null : () => onCommitted(result), baseRev, baseGen);
    }

    /// <summary>Saves <paramref name="draft"/>; on success swaps it in and runs <paramref name="onCommitted"/>. On
    /// failure keeps the live state and offers a Retry bound to this draft.</summary>
    private async Task<ActResult> CommitDraftAsync(WafraState draft, Func<Task>? onCommitted, long? baseRev = null, string? baseGen = null)
    {
        var baseVersion = _version;
        if (await TryCommitAsync(draft, onCommitted, baseRev ?? _rev, baseGen ?? _gen)) return ActResult.Saved;
        ShowDraftSaveError(draft, baseVersion, onCommitted);
        NotifyChanged();
        return ActResult.AppliedNotSaved;
    }

    private async Task<bool> TryCommitAsync(WafraState draft, Func<Task>? onCommitted, long baseRev, string baseGen)
    {
        if (!await WriteAsync(draft, baseRev, baseGen)) return false;
        State = draft;
        _version++;
        Saved?.Invoke();
        NotifyChanged();
        if (onCommitted is not null) await onCommitted();
        return true;
    }

    private void ShowDraftSaveError(WafraState draft, long baseVersion, Func<Task>? onCommitted)
    {
        // Conflict / read-only: the draft can't be committed over another tab's data → reload / recovery instead.
        // (After a reload the draft is stale by design: repeat the import on the fresh data.)
        if (LastSaveFailure is SaveFailure.Conflict or SaveFailure.ReadOnly) { ShowSaveError(); return; }
        _platform.Haptic();
        _toast.Error(_loc["err_storage"], new ToastAction(_loc["retry"], async () =>
        {
            // The draft was built from an older state: committing it now would drop the newer edits.
            if (_version != baseVersion) { ShowError("err_retry_stale"); return; }
            if (!await TryCommitAsync(draft, onCommitted, _rev, _gen)) ShowDraftSaveError(draft, baseVersion, onCommitted);
        }));
    }

    // ------------------------------------------------------------------ errors
    public void ShowError(DomainException e) => ShowError(e.Code);

    public void ShowError(string? code)
    {
        _platform.Haptic();
        var msg = code is not null && _loc.Has(code) ? _loc[code] : _loc["err_generic"] + (code is null ? "" : $" ({code})");
        _toast.Error(msg);
    }

    // ------------------------------------------------------------------ helpers
    public static DateOnly MonthStart(DateOnly d) => new(d.Year, d.Month, 1);

    // ------------------------------------------------------------------ disposal (scoped; also headless scopes)
    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_store is IWafraStoreEvents ev) ev.ExternalChange -= OnExternalChange;
        Saved -= ScheduleNotifications;
        _notifCts?.Cancel();
        _notifCts?.Dispose();
        _notifCts = null;
        Changed = null;
        Saved = null;
        NavigateRequested = null;
    }
}

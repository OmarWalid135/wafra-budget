namespace Wafra.Core;

/// <summary>
/// UI-facing holder of the current state: loads/saves through <see cref="IWafraStore"/>, runs the recurring catch-up
/// on load, and raises <see cref="Changed"/> after every successful mutation. Register as a scoped/singleton service.
/// Usage: <c>await session.MutateAsync((core, s) =&gt; core.AddTx(s, input));</c>
/// </summary>
public sealed class WafraSession
{
    private readonly IWafraStore _store;
    public WafraService Core { get; }
    public IClock Clock => Core.Clock;
    public WafraState State { get; private set; } = WafraService.DefaultState("ar");
    public bool Loaded { get; private set; }
    /// <summary>Store revision State was loaded at / last saved as (W31); passed as expectedRevision on every save.</summary>
    public long Revision { get; private set; }
    /// <summary>W70: generation of the ledger State belongs to (a new one for a new ledger); passed on every save.</summary>
    public string Generation { get; private set; } = StoreGeneration.New();
    /// <summary>Records auto-posted by the last LoadAsync (for the "posted today" toast).</summary>
    public IReadOnlyList<PostedRecurring> LastPosted { get; private set; } = Array.Empty<PostedRecurring>();
    public event Action? Changed;

    public WafraSession(IWafraStore store, WafraService core)
    {
        _store = store;
        Core = core;
    }
    public WafraSession(IWafraStore store, IClock? clock = null) : this(store, new WafraService(clock)) { }

    public DateOnly Today => Clock.Today;

    /// <summary>Loads (or creates a default state in <paramref name="lang"/>), migrates, posts due recurring,
    /// saves if anything changed. A ledger from a newer app throws DomainException(err_newer_version) and is NOT saved/overwritten.
    /// State and Revision are installed together (W31).</summary>
    public async Task<WafraState> LoadAsync(string lang = "ar")
    {
        var snap = await _store.LoadAsync().ConfigureAwait(false);
        var isNew = snap is null;
        var state = snap is null ? WafraService.DefaultState(lang) : WafraService.Migrate(snap.State);
        State = state; Revision = snap?.Revision ?? 0; Generation = snap?.Generation ?? StoreGeneration.New();
        var run = Core.CatchUpRecurring(State);
        LastPosted = run.Posted;
        Loaded = true;
        if (isNew || run.StateChanged) await SaveAsync().ConfigureAwait(false); // W28
        Changed?.Invoke();
        return State;
    }

    /// <summary>Saves State with Revision as the expected revision (StoreConflictException when the store moved on: reload).</summary>
    public async Task SaveAsync() => Revision = await _store.SaveAsync(State, Revision, Generation).ConfigureAwait(false);

    /// <summary>Runs a mutation; on success saves and raises Changed. DomainException propagates (state unchanged for validated ops).</summary>
    public async Task<T> MutateAsync<T>(Func<WafraService, WafraState, T> mutation)
    {
        var result = mutation(Core, State);
        await SaveAsync().ConfigureAwait(false);
        Changed?.Invoke();
        return result;
    }

    public Task MutateAsync(Action<WafraService, WafraState> mutation) =>
        MutateAsync<bool>((c, s) => { mutation(c, s); return true; });

    /// <summary>Replaces the whole state (e.g. "reset all"), saves and notifies.</summary>
    public async Task ReplaceAsync(WafraState state)
    {
        State = WafraService.Migrate(state);
        await SaveAsync().ConfigureAwait(false);
        Changed?.Invoke();
    }
}

/// <summary>In-memory store (tests, previews): JSON + revision + generation with compare-and-swap under a lock (W31/W70).</summary>
public sealed class InMemoryWafraStore : IWafraStore
{
    private readonly object _gate = new();
    private string? _json;
    private long _rev;
    private string _gen = StoreGeneration.Legacy;

    public InMemoryWafraStore() { }
    /// <summary>Starts with <paramref name="state"/> stored at revision 1 (generation <paramref name="generation"/>, default legacy).</summary>
    public InMemoryWafraStore(WafraState state, string generation = StoreGeneration.Legacy)
    {
        _json = WafraJson.SerializeState(state); _rev = 1; _gen = generation;
    }

    /// <summary>Number of successful SaveAsync calls (tests).</summary>
    public int Saves { get; private set; }
    /// <summary>Current stored revision (0 = empty).</summary>
    public long Revision { get { lock (_gate) return _rev; } }
    /// <summary>Current stored generation (meaningless when empty).</summary>
    public string Generation { get { lock (_gate) return _gen; } }

    public Task<StoreSnapshot?> LoadAsync()
    {
        lock (_gate)
            return Task.FromResult(_json is null ? null : new StoreSnapshot(WafraJson.DeserializeState(_json)!, _rev, _gen));
    }

    public Task<long> SaveAsync(WafraState s, long expectedRevision, string generation)
    {
        var json = WafraJson.SerializeState(s);
        lock (_gate)
        {
            if (expectedRevision != _rev || (_rev != 0 && generation != _gen))
                return Task.FromException<long>(new StoreConflictException($"Stored revision {_rev}/{_gen} != expected {expectedRevision}/{generation}; reload."));
            _json = json; _rev++; _gen = generation; Saves++;
            return Task.FromResult(_rev);
        }
    }

    /// <summary>Removes the stored ledger (like Delete all data): the next save is a first-run save (revision 0).</summary>
    public void Clear()
    {
        lock (_gate) { _json = null; _rev = 0; _gen = StoreGeneration.Legacy; }
    }
}

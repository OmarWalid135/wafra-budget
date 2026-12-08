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

    /// <summary>Loads (or creates a default state in <paramref name="lang"/>), migrates, re-verifies the Pro code, posts due recurring,
    /// saves if anything changed. A ledger from a newer app throws DomainException(err_newer_version) and is NOT saved/overwritten.</summary>
    public async Task<WafraState> LoadAsync(string lang = "ar")
    {
        var s = await _store.LoadAsync().ConfigureAwait(false);
        var isNew = s is null;
        State = s is null ? WafraService.DefaultState(lang) : WafraService.Migrate(s);
        await Core.VerifyProAsync(State).ConfigureAwait(false);
        var run = Core.CatchUpRecurring(State);
        LastPosted = run.Posted;
        Loaded = true;
        if (isNew || run.StateChanged) await _store.SaveAsync(State).ConfigureAwait(false); // W28
        Changed?.Invoke();
        return State;
    }

    public Task SaveAsync() => _store.SaveAsync(State);

    /// <summary>Runs a mutation; on success saves and raises Changed. DomainException propagates (state unchanged for validated ops).</summary>
    public async Task<T> MutateAsync<T>(Func<WafraService, WafraState, T> mutation)
    {
        var result = mutation(Core, State);
        await _store.SaveAsync(State).ConfigureAwait(false);
        Changed?.Invoke();
        return result;
    }

    public Task MutateAsync(Action<WafraService, WafraState> mutation) =>
        MutateAsync<bool>((c, s) => { mutation(c, s); return true; });

    /// <summary>Replaces the whole state (e.g. "reset all"), saves and notifies.</summary>
    public async Task ReplaceAsync(WafraState state)
    {
        State = WafraService.Migrate(state);
        await Core.VerifyProAsync(State).ConfigureAwait(false);
        await _store.SaveAsync(State).ConfigureAwait(false);
        Changed?.Invoke();
    }
}

/// <summary>In-memory store (tests, previews).</summary>
public sealed class InMemoryWafraStore : IWafraStore
{
    private string? _json;
    /// <summary>Number of SaveAsync calls (tests).</summary>
    public int Saves { get; private set; }
    public Task<WafraState?> LoadAsync() => Task.FromResult(_json is null ? null : WafraJson.DeserializeState(_json));
    public Task SaveAsync(WafraState s) { _json = WafraJson.SerializeState(s); Saves++; return Task.CompletedTask; }
}

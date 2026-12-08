using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using SQLite;
using Wafra.Core;

namespace Wafra.App.Services;

/// <summary>
/// <see cref="IWafraStore"/> on SQLite (sqlite-net-pcl 1.11 + SQLitePCLRaw 3: bundled SQLite on Android, system SQLite on iOS) in
/// <c>FileSystem.AppDataDirectory/wafra.db3</c> (app-private storage, removed on uninstall).
///
/// <para><b>Design: one row holding the whole state as JSON</b> (the same JSON as the web build and the
/// backup file, via <see cref="WafraJson"/>), plus a <c>Version</c> column with the state schema version.</para>
/// <list type="bullet">
/// <item><b>Atomic save.</b> The domain mutates the in-memory <see cref="WafraState"/> as a whole (e.g. posting
/// recurring items touches tx, recurring and goals at once). Writing a single row inside a transaction means a
/// crash or kill mid-save leaves either the old state or the new one, never a half-written mix across tables.
/// SQLite's journal (WAL) guarantees this even on power loss.</item>
/// <item><b>Identical semantics on every host.</b> Web (localStorage) and MAUI persist the exact same document, so
/// migrations (<c>WafraService.Migrate</c>) live in one place: Core.</item>
/// <item><b>Size is a non-issue</b>: years of household data stay in the low-megabyte range of JSON, so a
/// full rewrite per save is cheap compared with the UI work around it.</item>
/// </list>
/// <para><b>v4 (household sync):</b> normalized tables (one per entity, with UpdatedAt for last-write-wins and a
/// change log) become worthwhile only when records are synced individually. That is a planned v4 item; the
/// <c>Version</c> column lets that migration detect and convert this v3 layout.</para>
/// <para><b>W18 (review 2): revision compare-and-swap.</b> The row carries a persisted <c>rev</c>. Each store
/// <i>instance</i> remembers the revision it loaded or saved last; <see cref="SaveAsync"/> re-reads the stored revision
/// inside the write transaction and throws <see cref="StoreConflictException"/> if another writer saved in between
/// (same contract as the web store's localStorage CAS). The app's UI uses the DI singleton; the Android SMS receiver
/// uses its own instance (<see cref="CreateSibling"/>) when no UI is alive, so the two can never silently overwrite
/// each other. sqlite-net pools one locked connection per database file, so the read-compare-write transaction is
/// atomic across instances.</para>
/// </summary>
public sealed class SqliteWafraStore : IWafraStore, IWafraStoreEvents, IAsyncDisposable
{
    public const string DatabaseFileName = "wafra.db3";
    private const int RowId = 1;

    private readonly string _dbPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SQLiteAsyncConnection? _db;
    private string? _blockedReason; // W03: non-null = writes refused until ResetAsync
    private bool _loaded;           // W18: LoadAsync ran (a revision is known)
    private long? _knownRev;        // W18: revision loaded/saved last by THIS instance; null = no row existed

    /// <summary>
    /// Raised only by <see cref="RaiseExternalChange"/>: after a headless writer in this process (the Android SMS
    /// receiver while no WebView was alive) saved, so a live AppState reloads instead of overwriting that save.
    /// </summary>
    public event Action? ExternalChange;

    public void RaiseExternalChange() => ExternalChange?.Invoke();

#if !WAFRA_STORE_TESTS
    public SqliteWafraStore() : this(Path.Combine(FileSystem.AppDataDirectory, DatabaseFileName)) { }
#endif

    /// <summary>For tests / custom locations.</summary>
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(StateRow))]
    public SqliteWafraStore(string dbPath) => _dbPath = dbPath;

    public string DatabasePath => _dbPath;

    /// <summary>A second, independent writer on the same database file (own revision tracking). Do not dispose it
    /// while the main store is in use: sqlite-net shares the pooled connection per file.</summary>
    public SqliteWafraStore CreateSibling() => new(_dbPath);

    /// <summary>The revision this instance last loaded or saved (null = none / no row). For diagnostics and tests.</summary>
    public long? KnownRevision => _knownRev;

    /// <summary>
    /// W03: returns null ONLY when no state row exists (first run). A database error, an empty/invalid row, or a
    /// ledger written by a newer app version throws <see cref="InvalidDataException"/> (AppState shows Recovery)
    /// and blocks writes until <see cref="ResetAsync"/>, so onboarding can never overwrite real data.
    /// </summary>
    public async Task<WafraState?> LoadAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            StateRow? row;
            try
            {
                var db = await GetDbAsync().ConfigureAwait(false);
                row = await db.FindAsync<StateRow>(RowId).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SQLiteException or IOException or UnauthorizedAccessException)
            {
                throw Block("The on-device database could not be read.", ex);
            }

            if (row is null)
            {
                _blockedReason = null;
                _loaded = true;
                _knownRev = null;
                return null; // the ONLY first-run case
            }
            if (string.IsNullOrWhiteSpace(row.Json)) throw Block("Stored Wafra data is empty.");

            var version = WafraJson.PeekVersion(row.Json) ?? row.Version;
            if (version > WafraService.StateVersion)
                throw Block($"Stored Wafra data was written by a newer app version (data v{version}, this app v{WafraService.StateVersion}). Update the app; nothing was changed.");

            WafraState? state;
            try { state = WafraJson.DeserializeState(row.Json); }
            catch (Exception ex) { throw Block($"Stored Wafra data could not be read (schema v{row.Version}).", ex); }
            if (state is null) throw Block("Stored Wafra data is empty.");

            _blockedReason = null;
            _loaded = true;
            _knownRev = row.Rev;
            return state;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(WafraState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        // Serialize before touching the DB so a serialization bug can never produce a partial write.
        var json = WafraJson.SerializeState(s);
        var row = new StateRow
        {
            Id = RowId,
            Version = s.Version,
            Json = json,
            UpdatedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
        };

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_blockedReason is not null)
                throw new StoreReadOnlyException("Saving is blocked until the stored data is recovered or reset: " + _blockedReason);
            var db = await GetDbAsync().ConfigureAwait(false);
            var checkRevision = _loaded;
            var expected = _knownRev;
            await db.RunInTransactionAsync(conn =>
            {
                // W18: compare-and-swap on the persisted revision, inside the same transaction as the write.
                var exists = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM wafra_state WHERE id = ?", RowId) > 0;
                var current = exists ? conn.ExecuteScalar<long>("SELECT IFNULL(rev, 0) FROM wafra_state WHERE id = ?", RowId) : 0L;
                if (checkRevision && (expected is null ? exists : !exists || current != expected.Value))
                    throw new StoreConflictException("The data was changed by another writer (for example a bank SMS capture); reload.");
                row.Rev = current + 1;
                conn.InsertOrReplace(row);
            }).ConfigureAwait(false);
            _loaded = true;
            _knownRev = row.Rev;
        }
        finally
        {
            _gate.Release();
        }
#if WAFRA_SMS
        // SPEC v4 C: the SMS receiver may run with the app closed; it filters senders with this small cache
        // (sender IDs only, no message content) instead of loading the whole state for every SMS.
        SmsAllowlistCache.Write(Wafra.Core.WafraService.SmsAllowlist(s));
#endif
    }

    /// <summary>
    /// Explicit user decision on the Recovery screen: keeps a copy of the unreadable database file
    /// (<c>wafra.db3.corrupt-&lt;timestamp&gt;</c> next to it), then allows saving again.
    /// </summary>
    public async Task ResetAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_db is not null)
            {
                await _db.CloseAsync().ConfigureAwait(false);
                _db = null;
            }
            if (File.Exists(_dbPath))
            {
                var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                foreach (var suffix in new[] { "", "-wal", "-shm" })
                {
                    var f = _dbPath + suffix;
                    if (File.Exists(f)) File.Move(f, $"{_dbPath}.corrupt-{stamp}{suffix}");
                }
            }
            _blockedReason = null; // next GetDbAsync creates a fresh database
            _loaded = true;        // the fresh database has no row: the next save must not find one
            _knownRev = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private InvalidDataException Block(string reason, Exception? inner = null)
    {
        _blockedReason = reason;
        return new InvalidDataException(reason, inner);
    }

    private async Task<SQLiteAsyncConnection> GetDbAsync()
    {
        if (_db is not null) return _db;

        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var db = new SQLiteAsyncConnection(_dbPath,
            SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.FullMutex,
            storeDateTimeAsTicks: true);
        // WAL: readers never block the writer and a crash mid-write rolls back cleanly.
        await db.EnableWriteAheadLoggingAsync().ConfigureAwait(false);
        await db.CreateTableAsync<StateRow>().ConfigureAwait(false);
        _db = db;
        return db;
    }

    public async ValueTask DisposeAsync()
    {
        if (_db is not null)
        {
            await _db.CloseAsync().ConfigureAwait(false);
            _db = null;
        }
        _gate.Dispose();
    }

    /// <summary>The single state row. Table/column names are part of the on-device format: do not rename.</summary>
    [Table("wafra_state")]
    public sealed class StateRow
    {
        [PrimaryKey, Column("id")]
        public int Id { get; set; }

        /// <summary><see cref="WafraState.Version"/> of the JSON document (state schema version).</summary>
        [Column("version")]
        public int Version { get; set; }

        [Column("json"), SQLite.NotNull]
        public string Json { get; set; } = "";

        [Column("updated_at_utc")]
        public string UpdatedAtUtc { get; set; } = "";

        /// <summary>W18: incremented by every save (0 for rows written before review 2; column added by CreateTable).</summary>
        [Column("rev")]
        public long Rev { get; set; }
    }
}

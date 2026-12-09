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
/// <para><b>W18/W31: revision compare-and-swap bound to the snapshot.</b> The row carries a persisted <c>rev</c>.
/// <see cref="LoadAsync"/> returns the state together with the revision it was read at (<see cref="StoreSnapshot"/>), and
/// <see cref="SaveAsync"/> takes that revision explicitly. Inside the write transaction it re-reads the stored revision and
/// throws <see cref="StoreConflictException"/> unless the two are equal. The store keeps <b>no</b> mutable "known revision",
/// so a reload by one caller can never make another caller's stale snapshot pass the check. Revision 0 means "no row".
/// Rows written before review 2 (rev 0 or NULL) read as revision 1. sqlite-net serializes every transaction on one
/// locked connection per database file, so read-compare-write is atomic for every writer in the process.</para>
/// <para><b>W70: generation.</b> The row also carries a <c>generation</c> (see <see cref="StoreGeneration"/>), set by the
/// first-run save of a ledger. Every save must name the generation of the snapshot it was built from; a snapshot of a deleted
/// ledger (a stale UI or a headless SMS writer that loaded before Delete all data) is refused even when its revision number
/// happens to equal the new ledger's. Rows written before W70 (NULL generation) read as <see cref="StoreGeneration.Legacy"/>.</para>
/// </summary>
public sealed class SqliteWafraStore : IWafraStore, IWafraStoreEvents, IAsyncDisposable
{
    public const string DatabaseFileName = "wafra.db3";
    private const int RowId = 1;

    private readonly string _dbPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SQLiteAsyncConnection? _db;
    private string? _blockedReason; // W03: non-null = writes refused until ResetAsync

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

    /// <summary>Stored revision as exposed to callers: 0 = no row; legacy rows (rev 0/NULL) count as 1.</summary>
    private static long Normalize(bool exists, long rev) => exists ? Math.Max(rev, 1) : 0;

    /// <summary>
    /// W03: returns null ONLY when no state row exists (first run). A database error, an empty/invalid row, or a
    /// ledger written by a newer app version throws <see cref="InvalidDataException"/> (AppState shows Recovery)
    /// and blocks writes until <see cref="ResetAsync"/>, so onboarding can never overwrite real data.
    /// </summary>
    public async Task<StoreSnapshot?> LoadAsync()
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
                return null; // the ONLY first-run case (save with expectedRevision 0)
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
            return new StoreSnapshot(state, Normalize(true, row.Rev), StoreGeneration.Normalize(row.Generation));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<long> SaveAsync(WafraState s, long expectedRevision, string generation)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedRevision);
        if (!StoreGeneration.IsValid(generation)) throw new ArgumentException("Invalid ledger generation.", nameof(generation));
        // Serialize before touching the DB so a serialization bug can never produce a partial write.
        var json = WafraJson.SerializeState(s);
        var row = new StateRow
        {
            Id = RowId,
            Version = s.Version,
            Json = json,
            UpdatedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            Generation = generation,
        };

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_blockedReason is not null)
                throw new StoreReadOnlyException("Saving is blocked until the stored data is recovered or reset: " + _blockedReason);
            var db = await GetDbAsync().ConfigureAwait(false);
            await db.RunInTransactionAsync(conn =>
            {
                // W18/W31/W70: compare-and-swap on the persisted revision AND generation, in the same transaction as the write.
                var exists = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM wafra_state WHERE id = ?", RowId) > 0;
                var current = Normalize(exists, exists ? conn.ExecuteScalar<long>("SELECT IFNULL(rev, 0) FROM wafra_state WHERE id = ?", RowId) : 0L);
                if (current != expectedRevision)
                    throw new StoreConflictException("The data was changed by another writer (for example a bank SMS capture); reload.");
                if (exists && StoreGeneration.Normalize(conn.ExecuteScalar<string?>("SELECT generation FROM wafra_state WHERE id = ?", RowId)) != generation)
                    throw new StoreConflictException("This change belongs to a ledger that was deleted or replaced; reload.");
                row.Rev = current + 1;
                conn.InsertOrReplace(row);
            }).ConfigureAwait(false);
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
        return row.Rev;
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
            _blockedReason = null; // next GetDbAsync creates a fresh database: no row, so the next save expects revision 0
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// W64 "Delete all data": closes the database and DELETES the database file, its WAL/SHM journals and every recovery
    /// copy Wafra kept (<c>wafra.db3.corrupt-*</c>, see <see cref="ResetAsync"/>). Deleting the files (rather than
    /// overwriting the row) also leaves no old pages behind. The next save is a first-run save (revision 0).
    /// Throws if a file could not be deleted. (= <see cref="DeleteLedgerFileAsync"/> + <see cref="DeleteLeftoversAsync"/>.)
    /// </summary>
    public async Task PurgeAllAsync()
    {
        await DeleteLedgerFileAsync().ConfigureAwait(false);
        await DeleteLeftoversAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// W71 step 1 of Delete all data: closes the database and deletes the ledger file itself. This is the first destructive
    /// step: if it throws, nothing was deleted. After it, the store is empty (the next save is a first-run save) even if
    /// journals are left over: a new database is never opened next to an orphan journal (see <see cref="GetDbAsync"/>).
    /// </summary>
    public async Task DeleteLedgerFileAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await CloseAsync().ConfigureAwait(false);
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
            _blockedReason = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// W71 resume: deletes the stored ledger unless it is the fresh one (<paramref name="keepGeneration"/>), i.e. finishes
    /// a Delete all data that was interrupted before the old ledger file was removed. An unreadable ledger is deleted too
    /// (the user asked for it to go). Returns true if a ledger was deleted.
    /// </summary>
    public async Task<bool> DeleteLedgerUnlessGenerationAsync(string keepGeneration)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!File.Exists(_dbPath)) return false;
            string? stored = null;
            var readable = true;
            try
            {
                var db = await GetDbAsync().ConfigureAwait(false);
                var row = await db.FindAsync<StateRow>(RowId).ConfigureAwait(false);
                if (row is null) return false;
                stored = StoreGeneration.Normalize(row.Generation);
            }
            catch (Exception ex) when (ex is SQLiteException or IOException or UnauthorizedAccessException) { readable = false; }
            if (readable && stored == keepGeneration) return false;
            await CloseAsync().ConfigureAwait(false);
            File.Delete(_dbPath);
            _blockedReason = null;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// W71 cleanup step (idempotent, safe to repeat on every start while a purge is pending): deletes every recovery copy
    /// (<c>wafra.db3.corrupt-*</c>) and, only when the ledger file itself is gone, its orphan WAL/SHM/journal files.
    /// The journals of a live (fresh) ledger are never touched. Tries every file, then throws if any could not be deleted.
    /// </summary>
    public async Task DeleteLeftoversAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var dir = Path.GetDirectoryName(_dbPath)!;
            var name = Path.GetFileName(_dbPath);
            if (!Directory.Exists(dir)) return;
            var mainExists = File.Exists(_dbPath);
            List<Exception>? errors = null;
            foreach (var f in Directory.EnumerateFiles(dir, name + "*").ToList())
            {
                var n = Path.GetFileName(f);
                var orphanJournal = !mainExists && (n == name + "-wal" || n == name + "-shm" || n == name + "-journal");
                if (!orphanJournal && !n.StartsWith(name + ".corrupt-", StringComparison.Ordinal)) continue;
                try { File.Delete(f); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { (errors ??= []).Add(ex); }
            }
            if (errors is not null) throw new IOException($"{errors.Count} ledger leftover file(s) could not be deleted.", errors[0]);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task CloseAsync()
    {
        if (_db is not null)
        {
            await _db.CloseAsync().ConfigureAwait(false);
            _db = null;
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
        if (!File.Exists(_dbPath))
        {
            // W71: a Delete all data that removed the ledger but not its journals must never let SQLite replay the OLD
            // ledger's WAL/journal into a new database file: delete orphans first (throws, so nothing is opened, if it can't).
            foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
                if (File.Exists(_dbPath + suffix)) File.Delete(_dbPath + suffix);
        }
        var db = new SQLiteAsyncConnection(_dbPath,
            SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.FullMutex,
            storeDateTimeAsTicks: true);
        try
        {
            // WAL: readers never block the writer and a crash mid-write rolls back cleanly.
            await db.EnableWriteAheadLoggingAsync().ConfigureAwait(false);
            await db.CreateTableAsync<StateRow>().ConfigureAwait(false);
        }
        catch
        {
            // An unreadable file: release the handle, so Reset/Purge can move or delete the file (Windows locks open files).
            try { await db.CloseAsync().ConfigureAwait(false); } catch { /* already broken */ }
            throw;
        }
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

        /// <summary>W18: incremented by every save (0/NULL for rows written before review 2: read as 1; column added by CreateTable).</summary>
        [Column("rev")]
        public long Rev { get; set; }

        /// <summary>W70: ledger generation (NULL for rows written before review 15: read as <see cref="StoreGeneration.Legacy"/>;
        /// column added by CreateTable).</summary>
        [Column("generation")]
        public string? Generation { get; set; }
    }
}

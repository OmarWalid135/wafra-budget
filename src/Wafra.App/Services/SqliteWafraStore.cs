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

    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(StateRow))]
    public SqliteWafraStore() : this(Path.Combine(FileSystem.AppDataDirectory, DatabaseFileName)) { }

    /// <summary>For tests / custom locations.</summary>
    public SqliteWafraStore(string dbPath) => _dbPath = dbPath;

    public string DatabasePath => _dbPath;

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
            await db.RunInTransactionAsync(conn => conn.InsertOrReplace(row)).ConfigureAwait(false);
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
    }
}

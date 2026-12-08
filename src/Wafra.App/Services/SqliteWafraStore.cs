using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using SQLite;
using Wafra.Core;

namespace Wafra.App.Services;

/// <summary>
/// <see cref="IWafraStore"/> on SQLite (sqlite-net-pcl + SQLitePCLRaw bundle_green) in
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
public sealed class SqliteWafraStore : IWafraStore, IAsyncDisposable
{
    public const string DatabaseFileName = "wafra.db3";
    private const int RowId = 1;

    private readonly string _dbPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SQLiteAsyncConnection? _db;

    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(StateRow))]
    public SqliteWafraStore() : this(Path.Combine(FileSystem.AppDataDirectory, DatabaseFileName)) { }

    /// <summary>For tests / custom locations.</summary>
    public SqliteWafraStore(string dbPath) => _dbPath = dbPath;

    public string DatabasePath => _dbPath;

    public async Task<WafraState?> LoadAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var db = await GetDbAsync().ConfigureAwait(false);
            var row = await db.FindAsync<StateRow>(RowId).ConfigureAwait(false);
            if (row is null || string.IsNullOrWhiteSpace(row.Json)) return null; // first run

            // Corrupt data must NOT come back as null: AppState would then start fresh and the next save would
            // overwrite the user's data. Throwing lets the UI show the recovery screen (restore a backup / reset).
            WafraState? state;
            try
            {
                state = WafraJson.DeserializeState(row.Json);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"Stored Wafra data could not be read (schema v{row.Version}).", ex);
            }
            return state ?? throw new InvalidDataException("Stored Wafra data is empty.");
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
            var db = await GetDbAsync().ConfigureAwait(false);
            await db.RunInTransactionAsync(conn => conn.InsertOrReplace(row)).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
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

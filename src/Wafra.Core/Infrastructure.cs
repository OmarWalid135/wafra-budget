namespace Wafra.Core;

/// <summary>Domain error; <see cref="Code"/> is an i18n key (err_*), same codes as app/core.js.</summary>
public sealed class DomainException : Exception
{
    public string Code { get; }
    /// <summary>Optional diagnostic detail (e.g. "tx[3]" for err_backup).</summary>
    public string? Detail { get; }
    public DomainException(string code, string? detail = null) : base(code) { Code = code; Detail = detail; }
}

public static class ErrorCodes
{
    public const string Amount = "err_amount", Type = "err_type", Category = "err_category", Date = "err_date",
        NotFound = "err_not_found", Recurring = "err_recurring", Goal = "err_goal", WithdrawExceeds = "err_withdraw_exceeds",
        Wallet = "err_wallet", Member = "err_member", Debt = "err_debt", Overpay = "err_overpay", Asset = "err_asset",
        Loan = "err_loan", Expr = "err_expr",
        Backup = "err_backup", Currency = "err_currency",
        /// <summary>The stored/imported ledger was written by a newer app version (state.version &gt; StateVersion). Ask the user to update.</summary>
        NewerVersion = "err_newer_version",
        /// <summary>Invalid entry reminder (bad time/days, unknown id) or more than WafraService.MaxEntryReminders.</summary>
        Reminder = "err_reminder",
        /// <summary>Bank SMS capture: unknown/not-pending capture, bad sender, or nothing to remember.</summary>
        Capture = "err_capture",
        /// <summary>W56: household merge with a payload of another ContentHash schema (missing or different hashSchema): the two
        /// builds could pick different winners for equal-version records. UI text: "Your partner's Wafra is a different version.
        /// Update the app on both phones, then share again." Restoring a backup is not affected.</summary>
        MergeVersion = "err_merge_version";

    public static readonly IReadOnlyList<string> All = new[] { Amount, Type, Category, Date, NotFound, Recurring, Goal,
        WithdrawExceeds, Wallet, Member, Debt, Overpay, Asset, Loan, Expr, Backup, Currency, NewerVersion, Reminder, Capture, MergeVersion };
}

/// <summary>A loaded ledger bound to the store revision it was read at (W31) and the generation of the ledger (W70).
/// Revision 0 = no stored state.</summary>
public sealed record StoreSnapshot(WafraState State, long Revision, string Generation = StoreGeneration.Legacy);

/// <summary>
/// W70: every ledger has a generation ID, stored next to its revision. A new one is minted for every new ledger (first run,
/// Delete all data, Recovery "start fresh" / restore), so revision numbers that restart at 1 after a reset can never let a
/// snapshot of the OLD ledger pass the compare-and-swap of the NEW one. Ledgers stored before review 15 carry no generation:
/// they load as <see cref="Legacy"/> (and are saved with it explicitly from then on), so existing data keeps working.
/// </summary>
public static class StoreGeneration
{
    /// <summary>Generation of a ledger stored before W70 (no generation field/column).</summary>
    public const string Legacy = "legacy";

    /// <summary>A fresh random generation ID (32 hex chars).</summary>
    public static string New() => Guid.NewGuid().ToString("N");

    /// <summary>Stored value → generation (missing/empty = <see cref="Legacy"/>).</summary>
    public static string Normalize(string? stored) => string.IsNullOrEmpty(stored) ? Legacy : stored;

    /// <summary>Only [A-Za-z0-9_-], 1..64 chars (it is embedded in the web envelope without escaping).</summary>
    public static bool IsValid(string? g) =>
        !string.IsNullOrEmpty(g) && g.Length <= 64 && g.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

/// <summary>
/// Persistence port, implemented per host (SQLite in MAUI, localStorage in Blazor WASM). W31: the expected revision travels with
/// the snapshot, never as hidden per-instance store state, so a reload cannot "bless" an older in-memory snapshot.
/// </summary>
public interface IWafraStore
{
    /// <summary>The stored ledger, its revision and generation; null = nothing stored. Throws InvalidDataException for unreadable data.</summary>
    Task<StoreSnapshot?> LoadAsync();

    /// <summary>
    /// Compare-and-swap on revision AND generation (W70). <paramref name="expectedRevision"/> 0 = nothing may be stored yet:
    /// the new ledger is created with <paramref name="generation"/>. Otherwise writes only if the stored revision ==
    /// <paramref name="expectedRevision"/> and the stored generation == <paramref name="generation"/>, else throws
    /// StoreConflictException (a snapshot of a deleted/replaced ledger is always refused). Returns the new revision
    /// (&gt; expectedRevision). StoreReadOnlyException when blocked.
    /// </summary>
    Task<long> SaveAsync(WafraState s, long expectedRevision, string generation);
}

/// <summary>Time source (inject a fake in tests).</summary>
public interface IClock
{
    /// <summary>Local calendar date.</summary>
    DateOnly Today { get; }
    /// <summary>Current instant (used for UpdatedAt / created stamps).</summary>
    DateTimeOffset Now { get; }
    /// <summary>The ledger/device time zone used to turn absolute instants (e.g. SMS receivedAt) into local wall time (W25).</summary>
    TimeZoneInfo LocalZone => TimeZoneInfo.Local;
}

public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();
    public DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    public DateTimeOffset Now => DateTimeOffset.UtcNow;
}

/// <summary>Fixed/settable clock for tests and demos. Now advances by <see cref="Step"/> on every read (so LWW stamps are ordered).</summary>
public sealed class FixedClock : IClock
{
    private DateTimeOffset _now;
    public FixedClock(DateOnly today, DateTimeOffset? now = null)
    {
        Today = today;
        _now = now ?? new DateTimeOffset(today.ToDateTime(new TimeOnly(12, 0)), TimeZoneInfo.Local.GetUtcOffset(today.ToDateTime(new TimeOnly(12, 0)))).ToUniversalTime();
    }
    public DateOnly Today { get; set; }
    public TimeSpan Step { get; set; } = TimeSpan.FromMilliseconds(1);
    public DateTimeOffset Now { get { var n = _now; _now += Step; return n; } set => _now = value; }
    public TimeZoneInfo LocalZone { get; set; } = TimeZoneInfo.Local;
}


/// <summary>Host store: another tab/process saved a newer ledger; reload before saving again.</summary>
public sealed class StoreConflictException(string message) : Exception(message);

/// <summary>Host store: storage is read-only (e.g. the ledger was written by a newer app version or storage is unreadable).</summary>
public sealed class StoreReadOnlyException(string message) : Exception(message);

/// <summary>Optional host-store capabilities (multi-tab change notification, reset).</summary>
public interface IWafraStoreEvents
{
    event Action? ExternalChange;
    Task ResetAsync();
}

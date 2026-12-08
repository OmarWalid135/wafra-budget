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
        Loan = "err_loan", Expr = "err_expr", ProRequired = "err_pro_required", ProCode = "err_pro_code",
        Backup = "err_backup", Currency = "err_currency",
        /// <summary>The stored/imported ledger was written by a newer app version (state.version &gt; StateVersion). Ask the user to update.</summary>
        NewerVersion = "err_newer_version",
        /// <summary>Invalid entry reminder (bad time/days, unknown id) or more than WafraService.MaxEntryReminders.</summary>
        Reminder = "err_reminder",
        /// <summary>Bank SMS capture: unknown/not-pending capture, bad sender, or nothing to remember.</summary>
        Capture = "err_capture";

    public static readonly IReadOnlyList<string> All = new[] { Amount, Type, Category, Date, NotFound, Recurring, Goal,
        WithdrawExceeds, Wallet, Member, Debt, Overpay, Asset, Loan, Expr, ProRequired, ProCode, Backup, Currency, NewerVersion, Reminder, Capture };
}

/// <summary>A loaded ledger bound to the store revision it was read at (W31). Revision 0 = no stored state.</summary>
public sealed record StoreSnapshot(WafraState State, long Revision);

/// <summary>
/// Persistence port, implemented per host (SQLite in MAUI, localStorage in Blazor WASM). W31: the expected revision travels with
/// the snapshot, never as hidden per-instance store state, so a reload cannot "bless" an older in-memory snapshot.
/// </summary>
public interface IWafraStore
{
    /// <summary>The stored ledger and its revision; null = nothing stored. Throws InvalidDataException for unreadable data.</summary>
    Task<StoreSnapshot?> LoadAsync();

    /// <summary>
    /// Compare-and-swap: writes only if the stored revision == <paramref name="expectedRevision"/> (0 = nothing may be stored yet),
    /// else throws StoreConflictException. Returns the new revision (&gt; expectedRevision). StoreReadOnlyException when blocked.
    /// </summary>
    Task<long> SaveAsync(WafraState s, long expectedRevision);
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

/// <summary>Free-tier limits (same values as core.js `limits`).</summary>
public sealed record WafraLimits(int FreeGoals, int FreeRecurring, int FreeWallets, int FreeDebts, int FreeMembers, int FreeAssets);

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

using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Wafra.Core;

namespace Wafra.Mcp;

/// <summary>Command-line options of the server (also built directly by tests).</summary>
public sealed class WafraMcpOptions
{
    public required string LedgerPath { get; init; }
    public bool AllowWrite { get; init; }
    /// <summary>"ar" | "en"; null = the ledger's own Settings.Lang.</summary>
    public string? Lang { get; init; }
    public IClock Clock { get; init; } = SystemClock.Instance;
    /// <summary>null = stable "mcp-&lt;machine-hash&gt;".</summary>
    public string? DeviceId { get; init; }
    /// <summary>Backups kept next to the ledger.</summary>
    public int KeepBackups { get; init; } = 10;
    /// <summary>Full journal entries kept (undo history), and how many of the newest keep their stored result.</summary>
    public int JournalEntries { get; init; } = 500;
    public int JournalResults { get; init; } = 50;
    /// <summary>W36: accepted requestIds are remembered (compactly) for this many keys / this long, far longer than the entries.</summary>
    public int RequestKeys { get; init; } = 10_000;
    public TimeSpan RequestRetention { get; init; } = TimeSpan.FromDays(180);
    /// <summary>Hashes of expired requestIds kept so a reuse is refused (err_request_expired) rather than re-executed.</summary>
    public int ExpiredKeyHashes { get; init; } = 50_000;
}

/// <summary>A tool-level error with a readable message (shown to the AI client as an error result).</summary>
public sealed class ToolError(string message) : Exception(message);

/// <summary>One parsed line of the informational audit log (derived from the journal).</summary>
public sealed record AuditRecord(string Kind, string Id);
public sealed record AuditEntry(string Ts, string Op, string Tool, IReadOnlyList<AuditRecord> Records, string? UndoOf, string? RequestId);

/// <summary>A record an MCP write created or changed, with its post-write version: (UpdatedAt.UtcTicks, DeviceId), the LWW key.</summary>
public sealed class JournalRecord
{
    public string Kind { get; set; } = "";
    public string Id { get; set; } = "";
    public long Version { get; set; }
    public string Device { get; set; } = "";
    /// <summary>W52: WafraService.ContentHash of the record after the write (Core's third LWW key since W45). null in entries
    /// written before review 8.</summary>
    public string? Hash { get; set; }
    /// <summary>W55: hash schema <see cref="Hash"/> was computed with (Core's HashSchemaVersion). null in entries written before
    /// review 10 — including ones that carry a hash from an older algorithm — so their hash is never compared.</summary>
    public int? HashSchema { get; set; }
}

/// <summary>W36: compact record of an accepted requestId (kept much longer than full journal entries).</summary>
public sealed class RequestKey
{
    public string RequestId { get; set; } = "";
    public string Tool { get; set; } = "";
    /// <summary>Typed fingerprint (resolved values) and raw fingerprint (exact arguments): a retry must match either.</summary>
    public string Fp { get; set; } = "";
    public string RawFp { get; set; } = "";
    public string Op { get; set; } = "";
    public string Ts { get; set; } = "";
    /// <summary>W39: receipt backfilled from a pre-review-3 journal entry; only its legacy (lossy) fingerprint is known.</summary>
    public bool Legacy { get; set; }
}

/// <summary>
/// W20: one MCP write, stored INSIDE the ledger file (envelope key "mcpJournal") and committed by the same atomic replace as the
/// change itself. It is the source of truth for idempotent retries and undo; the audit log is only derived from it.
/// </summary>
public sealed class JournalEntry
{
    /// <summary>Operation id (GUID, "N" format).</summary>
    public string Op { get; set; } = "";
    public string Tool { get; set; } = "";
    public string Ts { get; set; } = "";
    /// <summary>Client-supplied idempotency key (optional).</summary>
    public string? RequestId { get; set; }
    /// <summary>SHA-256 of tool + normalized arguments (dedupe of identical writes within 10 s).</summary>
    public string Fingerprint { get; set; } = "";
    /// <summary>Records this op created (or, for set_budget, the category): what undo reverts.</summary>
    public List<JournalRecord> Records { get; set; } = new();
    /// <summary>Every record this op created or modified (incl. dependants such as a debt closed by a repayment), post-write versions.</summary>
    public List<JournalRecord> Touched { get; set; } = new();
    /// <summary>set_budget: the budget before / the budget the MCP set.</summary>
    public decimal? Prev { get; set; }
    public decimal? Set { get; set; }
    /// <summary>undo_last_write: the op it reverted. On a reverted op: the undo op.</summary>
    public string? UndoOf { get; set; }
    public string? UndoneBy { get; set; }
    /// <summary>The original tool result ({summary, data}), returned again on a retry. Dropped for old entries.</summary>
    public JsonElement? Result { get; set; }
}

public sealed class McpJournal
{
    public int Version { get; set; } = 1;
    public List<JournalEntry> Entries { get; set; } = new();
    public List<RequestKey> Requests { get; set; } = new();
    /// <summary>16-hex SHA-256 prefixes of requestIds that aged out of <see cref="Requests"/>.</summary>
    public List<string> ExpiredKeys { get; set; } = new();
}

/// <summary>State handed to a write's mutation: the journal (read-only use) and what the op created/touched.</summary>
public sealed class WriteContext(string op, McpJournal journal)
{
    public string Op { get; } = op;
    public McpJournal Journal { get; } = journal;
    internal List<(string Kind, string Id)> CreatedList { get; } = new();
    internal List<(string Kind, string Id)> TouchedList { get; } = new();
    public decimal? Prev { get; set; }
    public decimal? Set { get; set; }
    public string? UndoOf { get; set; }
    /// <summary>A record this op created (undo target; also touched).</summary>
    public void Created(string kind, string id) { CreatedList.Add((kind, id)); TouchedList.Add((kind, id)); }
    /// <summary>A record this op modified (its post-write version is recorded).</summary>
    public void Touched(string kind, string id) => TouchedList.Add((kind, id));
}

/// <summary>
/// The Wafra ledger file: a Wafra backup envelope ({app:'wafra', version, exported, state}) written with
/// WafraService.ExportJson (tombstones included, so the phone/web "Import partner file" = MergeHousehold works), plus an extra
/// top-level "mcpJournal" key that the app's importer ignores. Reads load a fresh snapshot on every call.
/// Writes: in-process gate + &lt;ledger&gt;.lock (no concurrent writers), idempotency check against the journal, one backup per
/// server session (last N kept), ONE atomic replace holding both the change and its journal entry, then the informational
/// audit log is reconciled from the journal (a crash between the two loses nothing: the next start re-derives it).
/// </summary>
public sealed class LedgerStore
{
    public const string JournalKey = "mcpJournal";
    /// <summary>Best-effort dedupe window for calls WITHOUT a requestId.</summary>
    public static readonly TimeSpan DedupeWindow = TimeSpan.FromSeconds(10);

    public WafraMcpOptions Options { get; }
    public WafraService Core { get; }
    public string DeviceId { get; }
    public string LedgerPath { get; }
    public string AuditPath => LedgerPath + ".audit.log";
    public string LockPath => LedgerPath + ".lock";
    public DateOnly Today => Core.Clock.Today;
    public bool AllowWrite => Options.AllowWrite;

    /// <summary>Test hook: called with a stage name ("after-save") to simulate a crash.</summary>
    internal Action<string>? FaultInjector { get; set; }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _backedUp;

    private static readonly JsonSerializerOptions JournalJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    public LedgerStore(WafraMcpOptions options)
    {
        Options = options;
        LedgerPath = Path.GetFullPath(options.LedgerPath);
        Core = new WafraService(options.Clock);
        DeviceId = string.IsNullOrWhiteSpace(options.DeviceId) ? MachineDeviceId() : options.DeviceId!;
    }

    /// <summary>"mcp-" + first 12 hex chars of SHA-256(machine name | user name): stable per machine, not reversible.</summary>
    public static string MachineDeviceId()
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName + "|" + Environment.UserName));
        return "mcp-" + Convert.ToHexString(bytes)[..12].ToLowerInvariant();
    }

    /// <summary>Output language: --lang, else the ledger's language.</summary>
    public string Lang(WafraState s) => Options.Lang is "en" or "ar" ? Options.Lang : s.Settings?.Lang == "en" ? "en" : "ar";

    /// <summary>
    /// Startup: a missing file is created from DefaultState only with --allow-write (else FileNotFoundException); an existing file
    /// must load. Also re-derives audit lines that a crash may have lost.
    /// </summary>
    public void EnsureExists()
    {
        if (File.Exists(LedgerPath))
        {
            var (_, journal) = LoadAll();
            if (AllowWrite) TryReconcileAudit(journal);
            return;
        }
        if (!AllowWrite) throw new FileNotFoundException("Ledger file not found (start with --allow-write to create a new one).", LedgerPath);
        var dir = Path.GetDirectoryName(LedgerPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _gate.Wait();
        try
        {
            using var _ = AcquireFileLock();
            if (File.Exists(LedgerPath)) return;
            var s = WafraService.DefaultState(Options.Lang ?? "ar");
            s.Settings.DeviceId = DeviceId;
            Save(s, new McpJournal());
        }
        finally { _gate.Release(); }
    }

    // ------------------------------------------------------------------ read

    /// <summary>Fresh snapshot of the ledger (migrated, due recurring items posted in memory, like the app does on open).</summary>
    public WafraState Load() => LoadAll().State;

    /// <summary>The ledger and its MCP journal.</summary>
    public (WafraState State, McpJournal Journal) LoadAll() => Parse(ReadText());

    private string ReadText()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var fs = new FileStream(LedgerPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs, Encoding.UTF8);
                return sr.ReadToEnd();
            }
            catch (FileNotFoundException) { throw new ToolError("Ledger file not found: " + Path.GetFileName(LedgerPath)); }
            catch (IOException) when (attempt < 20) { Thread.Sleep(50); }
            catch (UnauthorizedAccessException) when (attempt < 20) { Thread.Sleep(50); }
        }
    }

    /// <summary>Parses a Wafra backup envelope (optionally with mcpJournal) or a raw state JSON. Newer schema → err_newer_version.</summary>
    internal (WafraState State, McpJournal Journal) Parse(string json)
    {
        json = json.TrimStart('﻿');
        var v = WafraJson.PeekVersion(json);
        if (v > WafraService.StateVersion) throw new DomainException(ErrorCodes.NewerVersion);
        WafraState? s;
        var journal = new McpJournal();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new DomainException(ErrorCodes.Backup, "root");
            if (root.TryGetProperty("app", out var app) && app.ValueKind == JsonValueKind.String && app.GetString() != "wafra")
                throw new DomainException(ErrorCodes.Backup, "app");
            var isEnvelope = root.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.Object;
            s = isEnvelope ? WafraJson.DeserializeState(st) : WafraJson.DeserializeState(json);
            if (isEnvelope && root.TryGetProperty(JournalKey, out var j) && j.ValueKind == JsonValueKind.Object)
                journal = j.Deserialize<McpJournal>(JournalJson) ?? new McpJournal();
        }
        catch (JsonException e) { throw new DomainException(ErrorCodes.Backup, "json: " + e.Path); }
        if (s is null) throw new DomainException(ErrorCodes.Backup, "empty");
        s = WafraService.Migrate(s);
        s.Settings.DeviceId = DeviceId;
        Core.PostDueRecurring(s);
        return (s, journal);
    }

    // ------------------------------------------------------------------ write

    /// <summary>
    /// Runs one write.
    /// Idempotency with a requestId (W20/W36): a remembered key (same tool, and the same typed OR raw fingerprint) returns the
    /// original result, or, if that result was evicted, a replay marker with the op id; it never re-executes. A key reused for a
    /// different write is refused; a key older than the retention is refused with err_request_expired.
    /// Without a requestId: best-effort dedupe of an identical typed request (W37) within 10 seconds.
    /// Then: mutate (through WafraService) → journal entry with post-write versions → backup (first write of the session) →
    /// ONE atomic save of ledger + journal → derive the audit log (never throws after the commit).
    /// A DomainException/ToolError from the fingerprint or the mutation aborts without saving anything.
    /// </summary>
    /// <param name="typedFingerprint">Canonical fingerprint of the RESOLVED request (amount values, ids, ISO dates, exact notes).</param>
    /// <param name="rawArgs">The exact arguments in the tool's fixed order: give the raw fingerprint (trim + NFC; used when the typed one
    /// can't be resolved any more) and the legacy pre-review-3 fingerprint (W39 upgrade check).</param>
    public ToolOutput Write(string tool, string? requestId, Func<WafraState, string> typedFingerprint, string?[] rawArgs,
        Func<WafraState, WriteContext, ToolOutput> mutate)
    {
        if (!AllowWrite)
            throw new ToolError("Writes are disabled: this Wafra MCP server is read-only. Restart it with --allow-write to let the assistant add or change records.");
        requestId = string.IsNullOrWhiteSpace(requestId) ? null : requestId.Trim();
        if (requestId is { Length: > 100 }) throw new ToolError("requestId is too long (max 100 characters).");
        _gate.Wait();
        try
        {
            using var _ = AcquireFileLock();
            var (state, journal) = LoadAll();
            BackfillLegacyReceipts(journal);
            var now = Core.Clock.Now.ToUniversalTime();
            var rawFingerprint = WriteTools.Raw(tool, rawArgs);
            string fp;

            if (requestId is not null)
            {
                var key = journal.Requests.LastOrDefault(r => r.RequestId == requestId);
                if (key is not null)
                {
                    if (Age(key.Ts, now) > Options.RequestRetention) throw Expired(requestId);
                    if (key.Legacy)
                    {
                        // W39: written before review 3. The old fingerprint folded case/spaces/digits, so it can only show the
                        // arguments DIFFER; a match is treated as the same request. Either way the write is never executed again.
                        if (key.Tool != tool || key.Fp != WriteTools.LegacyFingerprint(tool, rawArgs))
                            throw new ToolError($"requestId \"{requestId}\" was already used (op {key.Op}, {key.Ts}, {key.Tool}, recorded by an earlier " +
                                "Wafra.Mcp version) and its arguments can't be proven equal to this call. Nothing was written. " +
                                $"Original operation id: {key.Op}. Check list_transactions; use a new requestId for a different write.");
                        return Replay(journal.Entries.FirstOrDefault(e => e.Op == key.Op), key, "same requestId (recorded by an earlier Wafra.Mcp version)");
                    }
                    string? typed;
                    try { typed = typedFingerprint(state); }
                    catch (Exception e) when (e is ToolError or DomainException) { typed = null; }
                    if (key.Tool != tool || (key.Fp != typed && key.RawFp != rawFingerprint))
                        throw new ToolError($"requestId \"{requestId}\" was already used for a different write ({key.Tool}, op {key.Op}). Use a new requestId.");
                    var prior = journal.Entries.FirstOrDefault(e => e.Op == key.Op);
                    return Replay(prior, key, "same requestId");
                }
                if (journal.ExpiredKeys.Contains(KeyHash(requestId))) throw Expired(requestId);
                fp = typedFingerprint(state);
            }
            else
            {
                fp = typedFingerprint(state);
                var dup = journal.Entries.LastOrDefault(e => e.Tool == tool && e.Fingerprint == fp && e.UndoneBy is null
                    && Age(e.Ts, now) is var age && age >= TimeSpan.Zero && age <= DedupeWindow);
                if (dup is not null) return Replay(dup, null, "identical write within 10 seconds (best-effort dedupe; send a requestId for reliable retries)");
            }

            var ctx = new WriteContext(Guid.NewGuid().ToString("N"), journal);
            var result = mutate(state, ctx);
            var ts = IsoDate.Stamp(now);
            var entry = new JournalEntry
            {
                Op = ctx.Op, Tool = tool, Ts = ts, RequestId = requestId, Fingerprint = fp,
                Records = ctx.CreatedList.Select(r => Rec(state, r.Kind, r.Id)).ToList(),
                Touched = ctx.TouchedList.Distinct().Select(r => Rec(state, r.Kind, r.Id)).ToList(),
                Prev = ctx.Prev, Set = ctx.Set, UndoOf = ctx.UndoOf,
                Result = Output.ToElement(new { summary = result.Summary, data = result.Data }),
            };
            if (ctx.UndoOf is not null && journal.Entries.FirstOrDefault(e => e.Op == ctx.UndoOf) is { } target) target.UndoneBy = ctx.Op;
            journal.Entries.Add(entry);
            if (requestId is not null)
                journal.Requests.Add(new RequestKey { RequestId = requestId, Tool = tool, Fp = fp, RawFp = rawFingerprint, Op = ctx.Op, Ts = ts });
            Trim(journal, now);

            if (!_backedUp) { Backup(); _backedUp = true; }
            Save(state, journal);
            FaultInjector?.Invoke("after-save"); // test hook: simulates the process dying right after the commit
            TryReconcileAudit(journal);
            return result;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// W39: journals written before review 3 kept requestIds only inside Entries. Under the file lock, every retained keyed entry
    /// without a receipt gets one (Legacy = true, Fp = the entry's old fingerprint); it is saved with the next write.
    /// </summary>
    internal static int BackfillLegacyReceipts(McpJournal j)
    {
        var known = j.Requests.Select(r => r.RequestId).ToHashSet(StringComparer.Ordinal);
        var added = 0;
        foreach (var e in j.Entries)
        {
            if (e.RequestId is null || known.Contains(e.RequestId)) continue;
            j.Requests.Add(new RequestKey { RequestId = e.RequestId, Tool = e.Tool, Fp = e.Fingerprint, RawFp = "", Op = e.Op, Ts = e.Ts, Legacy = true });
            known.Add(e.RequestId);
            added++;
        }
        if (added > 0) j.Requests = j.Requests.OrderBy(r => r.Ts, StringComparer.Ordinal).ToList();
        return added;
    }

    private static TimeSpan Age(string ts, DateTimeOffset now) =>
        DateTimeOffset.TryParse(ts, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t)
            ? now - t.ToUniversalTime() : TimeSpan.MaxValue;

    private ToolError Expired(string requestId) => new(
        $"[err_request_expired] requestId \"{requestId}\" is older than the retention ({Options.RequestRetention.TotalDays:0} days / {Options.RequestKeys} keys) " +
        "and is no longer tracked. It is refused so it can't post twice; check list_transactions, then use a new requestId if the write is really missing.");

    internal static string KeyHash(string requestId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(requestId)))[..16].ToLowerInvariant();

    private static ToolOutput Replay(JournalEntry? e, RequestKey? key, string why)
    {
        var op = e?.Op ?? key!.Op;
        var ts = e?.Ts ?? key!.Ts;
        string summary;
        JsonObject data;
        if (e?.Result is JsonElement r)
        {
            summary = r.TryGetProperty("summary", out var s) ? s.GetString() ?? "" : "";
            data = r.TryGetProperty("data", out var d) ? JsonNode.Parse(d.GetRawText()) as JsonObject ?? new JsonObject() : new JsonObject();
            summary += " (Already recorded earlier; nothing was written again.)";
        }
        else
        {
            summary = $"Already recorded earlier (op {op}, {ts}); nothing was written again. The original result is no longer available; use the list tools to see the record.";
            data = new JsonObject { ["resultAvailable"] = false, ["note"] = "result no longer available" };
        }
        data["replayed"] = true;
        data["replayReason"] = why;
        data["originalOp"] = op;
        data["originalTs"] = ts;
        if (e?.UndoneBy is not null) { data["undoneLater"] = true; summary += " Note: that write was undone afterwards."; }
        return new ToolOutput(summary, data);
    }

    private void Trim(McpJournal j, DateTimeOffset now)
    {
        if (j.Entries.Count > Options.JournalEntries) j.Entries.RemoveRange(0, j.Entries.Count - Options.JournalEntries);
        for (var i = 0; i < j.Entries.Count - Options.JournalResults; i++) j.Entries[i].Result = null;
        var keep = j.Requests.Where(r => Age(r.Ts, now) <= Options.RequestRetention).TakeLast(Options.RequestKeys).ToHashSet();
        foreach (var gone in j.Requests.Where(r => !keep.Contains(r))) j.ExpiredKeys.Add(KeyHash(gone.RequestId));
        j.Requests = j.Requests.Where(keep.Contains).ToList();
        if (j.ExpiredKeys.Count > Options.ExpiredKeyHashes) j.ExpiredKeys.RemoveRange(0, j.ExpiredKeys.Count - Options.ExpiredKeyHashes);
    }

    /// <summary>The live entity behind a journal record kind (tx, goalTx, debt, debtPayment, categoryBudget), incl. tombstones.</summary>
    public static SyncEntity? Entity(WafraState s, string kind, string id) => kind switch
    {
        "tx" => WafraService.FindAny(s.Tx, id),
        "goalTx" => WafraService.FindAny(s.GoalTx, id),
        "debt" => WafraService.FindAny(s.Debts, id),
        "debtPayment" => WafraService.FindAny(s.DebtPayments, id),
        "categoryBudget" => WafraService.FindAny(s.Categories, id),
        _ => null,
    };

    private static JournalRecord Rec(WafraState s, string kind, string id)
    {
        var e = Entity(s, kind, id);
        return new() { Kind = kind, Id = id, Version = e?.UpdatedAt.UtcTicks ?? 0, Device = e?.DeviceId ?? "", Hash = e is null ? null : StoredHash(e), HashSchema = e is null ? null : CurrentHashSchema };
    }

    /// <summary>W55: schema of WafraService.ContentHash this build computes. = Core's WafraService.HashSchemaVersion.</summary>
    public const int CurrentHashSchema = WafraService.HashSchemaVersion;

    /// <summary>ContentHash of the record as it will be stored and re-read (round-tripped through the ledger's JSON contract).</summary>
    public static string StoredHash(SyncEntity e)
    {
        return WafraService.ContentHash(RoundTrip(e));
    }

    /// <summary>The record as it is stored and re-read (through the ledger's JSON contract).</summary>
    public static SyncEntity RoundTrip(SyncEntity e) =>
        (SyncEntity)JsonSerializer.Deserialize(JsonSerializer.Serialize(e, e.GetType(), WafraJson.Options), e.GetType(), WafraJson.Options)!;

    /// <summary>The newest post-write version (UpdatedAt ticks, DeviceId) the MCP recorded for a record (null = never touched).</summary>
    public static JournalRecord? LastKnownVersion(McpJournal j, string kind, string id)
    {
        for (var i = j.Entries.Count - 1; i >= 0; i--)
            foreach (var t in j.Entries[i].Touched)
                if (t.Kind == kind && t.Id == id) return t;
        return null;
    }

    private FileStream AcquireFileLock()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException) when (attempt < 100) { Thread.Sleep(50); }
            catch (UnauthorizedAccessException) when (attempt < 100) { Thread.Sleep(50); }
            catch (IOException) { throw new ToolError("The ledger is locked by another writer (" + Path.GetFileName(LockPath) + "). Try again in a moment."); }
        }
    }

    /// <summary>Atomic save of the envelope + journal: write a temp file in the same folder, then replace the ledger.</summary>
    private void Save(WafraState state, McpJournal journal)
    {
        var root = JsonNode.Parse(Core.ExportJson(state, includeDeleted: true))!.AsObject();
        root[JournalKey] = JsonSerializer.SerializeToNode(journal, JournalJson);
        var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var tmp = LedgerPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        try
        {
            if (File.Exists(LedgerPath)) File.Replace(tmp, LedgerPath, null, ignoreMetadataErrors: true);
            else File.Move(tmp, LedgerPath);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>Copies the ledger to &lt;ledger&gt;.bak-yyyyMMdd-HHmmss-fff and keeps the newest N backups.</summary>
    private void Backup()
    {
        if (!File.Exists(LedgerPath)) return;
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
        File.Copy(LedgerPath, LedgerPath + ".bak-" + stamp, overwrite: true);
        foreach (var old in ListBackups().Skip(Math.Max(1, Options.KeepBackups))) { try { File.Delete(old); } catch (IOException) { } }
    }

    /// <summary>Backups of this ledger, newest first.</summary>
    public IReadOnlyList<string> ListBackups()
    {
        var dir = Path.GetDirectoryName(LedgerPath)!;
        var prefix = Path.GetFileName(LedgerPath) + ".bak-";
        return Directory.GetFiles(dir, prefix + "*").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).ToList();
    }

    // ------------------------------------------------------------------ audit (informational, derived from the journal)

    /// <summary>W20: the audit log is derived and informational, so a failure to append it must never fail a committed write.
    /// The exception TYPE (never data) goes to stderr; the missing lines are re-derived at the next write or start.</summary>
    internal void TryReconcileAudit(McpJournal journal)
    {
        try { ReconcileAudit(journal); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            try { Console.Error.WriteLine($"wafra-mcp: audit log append failed ({e.GetType().Name}); it will be rebuilt from the ledger journal on the next start."); }
            catch (IOException) { }
        }
    }

    /// <summary>Appends a line for every journal entry not yet in the audit log (timestamp, op, tool, ids; no amounts or notes).</summary>
    internal void ReconcileAudit(McpJournal journal)
    {
        var known = ReadAudit().Select(a => a.Op).ToHashSet(StringComparer.Ordinal);
        var sb = new StringBuilder();
        foreach (var e in journal.Entries.Where(e => !known.Contains(e.Op)))
        {
            var o = new JsonObject
            {
                ["ts"] = e.Ts, ["op"] = e.Op, ["tool"] = e.Tool, ["device"] = DeviceId,
                ["records"] = new JsonArray((e.Records.Count > 0 ? e.Records : e.Touched).Select(r => (JsonNode)new JsonObject { ["kind"] = r.Kind, ["id"] = r.Id }).ToArray()),
            };
            if (e.RequestId is not null) o["requestId"] = e.RequestId;
            if (e.UndoOf is not null) o["undoOf"] = e.UndoOf;
            sb.Append(o.ToJsonString()).Append('\n');
        }
        if (sb.Length > 0) File.AppendAllText(AuditPath, sb.ToString(), new UTF8Encoding(false));
    }

    /// <summary>All audit entries in file order (unreadable lines are skipped).</summary>
    public List<AuditEntry> ReadAudit()
    {
        var list = new List<AuditEntry>();
        if (!File.Exists(AuditPath)) return list;
        foreach (var line in File.ReadAllLines(AuditPath, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var n = JsonNode.Parse(line)!.AsObject();
                var recs = (n["records"] as JsonArray ?? new JsonArray())
                    .Select(r => new AuditRecord((string?)r?["kind"] ?? "", (string?)r?["id"] ?? "")).ToList();
                list.Add(new AuditEntry((string?)n["ts"] ?? "", (string?)n["op"] ?? "", (string?)n["tool"] ?? "", recs,
                    (string?)n["undoOf"], (string?)n["requestId"]));
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { }
        }
        return list;
    }
}

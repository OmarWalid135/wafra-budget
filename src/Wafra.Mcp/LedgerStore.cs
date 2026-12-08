using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
}

/// <summary>A tool-level error with a readable message (shown to the AI client as an error result).</summary>
public sealed class ToolError(string message) : Exception(message);

/// <summary>One record touched by a write (for the audit log and undo).</summary>
public sealed record AuditRecord(string Kind, string Id);

/// <summary>What a write tool reports to the audit log. Prev holds only what undo needs (set_budget: the previous budget).</summary>
public sealed record AuditInfo(IReadOnlyList<AuditRecord> Records, string? UndoOf = null, decimal? Prev = null);

/// <summary>One parsed audit-log line.</summary>
public sealed record AuditEntry(string Ts, string Op, string Tool, IReadOnlyList<AuditRecord> Records, string? UndoOf, decimal? Prev);

/// <summary>
/// The Wafra ledger file: a Wafra backup envelope ({app:'wafra', version, exported, state}) written with
/// WafraService.ExportJson (tombstones included, so the phone/web "Import partner file" = MergeHousehold works).
/// Reads load a fresh snapshot on every call (the user may drop a new export over the file at any time).
/// Writes: in-process gate + &lt;ledger&gt;.lock file (no concurrent writers), one backup per server session
/// (&lt;ledger&gt;.bak-&lt;timestamp&gt;, last N kept), atomic save (temp + replace) and one audit line per write.
/// </summary>
public sealed class LedgerStore
{
    public WafraMcpOptions Options { get; }
    public WafraService Core { get; }
    public string DeviceId { get; }
    public string LedgerPath { get; }
    public string AuditPath => LedgerPath + ".audit.log";
    public string LockPath => LedgerPath + ".lock";
    public DateOnly Today => Core.Clock.Today;
    public bool AllowWrite => Options.AllowWrite;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _backedUp;

    public LedgerStore(WafraMcpOptions options)
    {
        Options = options;
        LedgerPath = Path.GetFullPath(options.LedgerPath);
        Core = new WafraService(options.Clock, new EcdsaEntitlementVerifier());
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
    /// Startup check. Missing file: with --allow-write a new ledger is created from DefaultState; otherwise FileNotFoundException.
    /// Also validates that the existing file loads (throws DomainException otherwise).
    /// </summary>
    public void EnsureExists()
    {
        if (File.Exists(LedgerPath)) { Load(); return; }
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
            Save(s);
            AppendAudit("create_ledger", new AuditInfo(Array.Empty<AuditRecord>()));
        }
        finally { _gate.Release(); }
    }

    // ------------------------------------------------------------------ read

    /// <summary>Fresh snapshot of the ledger (migrated, due recurring items posted in memory, like the app does on open).</summary>
    public WafraState Load() => Parse(ReadText());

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

    /// <summary>Parses a Wafra backup envelope or a raw state JSON. Newer schema → err_newer_version; bad file → err_backup.</summary>
    internal WafraState Parse(string json)
    {
        json = json.TrimStart('﻿');
        var v = WafraJson.PeekVersion(json);
        if (v > WafraService.StateVersion) throw new DomainException(ErrorCodes.NewerVersion);
        WafraState? s;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new DomainException(ErrorCodes.Backup, "root");
            if (root.TryGetProperty("app", out var app) && app.ValueKind == JsonValueKind.String && app.GetString() != "wafra")
                throw new DomainException(ErrorCodes.Backup, "app");
            s = root.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.Object
                ? WafraJson.DeserializeState(st)
                : WafraJson.DeserializeState(json);
        }
        catch (JsonException e) { throw new DomainException(ErrorCodes.Backup, "json: " + e.Path); }
        if (s is null) throw new DomainException(ErrorCodes.Backup, "empty");
        s = WafraService.Migrate(s);
        s.Settings.DeviceId = DeviceId;
        Core.VerifyProAsync(s).GetAwaiter().GetResult();
        Core.PostDueRecurring(s);
        return s;
    }

    // ------------------------------------------------------------------ write

    /// <summary>
    /// Runs one write: lock → load fresh → backup (first write of the session) → mutate (through WafraService) → atomic save →
    /// audit line. A DomainException/ToolError from the mutation aborts without saving anything.
    /// </summary>
    public T Write<T>(string tool, Func<WafraState, (T Result, AuditInfo Audit)> mutate)
    {
        if (!AllowWrite)
            throw new ToolError("Writes are disabled: this Wafra MCP server is read-only. Restart it with --allow-write to let the assistant add or change records.");
        _gate.Wait();
        try
        {
            using var _ = AcquireFileLock();
            var state = Load();
            var (result, audit) = mutate(state);
            if (!_backedUp) { Backup(); _backedUp = true; }
            Save(state);
            AppendAudit(tool, audit);
            return result;
        }
        finally { _gate.Release(); }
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

    /// <summary>Atomic save: write a temp file in the same folder, then replace the ledger.</summary>
    private void Save(WafraState state)
    {
        var json = Core.ExportJson(state, includeDeleted: true);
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

    // ------------------------------------------------------------------ audit

    private void AppendAudit(string tool, AuditInfo info)
    {
        var o = new JsonObject
        {
            ["ts"] = IsoDate.Stamp(DateTimeOffset.UtcNow),
            ["op"] = Guid.NewGuid().ToString("N")[..12],
            ["tool"] = tool,
            ["device"] = DeviceId,
            ["records"] = new JsonArray(info.Records.Select(r => (JsonNode)new JsonObject { ["kind"] = r.Kind, ["id"] = r.Id }).ToArray()),
        };
        if (info.UndoOf is not null) o["undoOf"] = info.UndoOf;
        if (info.Prev is decimal p) o["prev"] = p;
        File.AppendAllText(AuditPath, o.ToJsonString() + "\n", new UTF8Encoding(false));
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
                    (string?)n["undoOf"], n["prev"] is JsonNode pv ? pv.GetValue<decimal>() : null));
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { }
        }
        return list;
    }
}

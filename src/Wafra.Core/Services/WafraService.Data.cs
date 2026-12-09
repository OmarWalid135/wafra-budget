using System.Text;
using System.Text.Json;

namespace Wafra.Core;

public sealed partial class WafraService
{
    // ================================================================ backup / household merge
    private static readonly string[] CollectionKeys =
        { "categories", "wallets", "tx", "recurring", "goals", "goalTx", "debts", "debtPayments", "loans", "assets",
          "smsSenders", "pendingCaptures", "captureRules" };

    /// <summary>
    /// Backup envelope {app:'wafra', version:2, exported, state} as indented JSON (same format as JS exportJSON).
    /// includeDeleted = true keeps tombstones (needed for household sync); pass false for a file meant for the JS prototype.
    /// </summary>
    public string ExportJson(WafraState state, bool includeDeleted = true)
    {
        var s = WafraJson.Clone(state);
        if (!includeDeleted)
        {
            s.Settings.Members.RemoveAll(x => x.Deleted);
            s.Categories.RemoveAll(x => x.Deleted); s.Wallets.RemoveAll(x => x.Deleted); s.Tx.RemoveAll(x => x.Deleted);
            s.Recurring.RemoveAll(x => x.Deleted); s.Goals.RemoveAll(x => x.Deleted); s.GoalTx.RemoveAll(x => x.Deleted);
            s.Debts.RemoveAll(x => x.Deleted); s.DebtPayments.RemoveAll(x => x.Deleted); s.Loans.RemoveAll(x => x.Deleted);
            s.Assets.RemoveAll(x => x.Deleted);
            s.SmsSenders.RemoveAll(x => x.Deleted); s.PendingCaptures.RemoveAll(x => x.Deleted); s.CaptureRules.RemoveAll(x => x.Deleted);
        }
        return WafraJson.SerializeBackup(new WafraBackup { App = "wafra", Version = EnvelopeVersion, Exported = NowStamp(), HashSchema = HashSchemaVersion, State = s });
    }

    private sealed class Payload
    {
        public required WafraState Src;
        public required List<Member> Members;
        public required string SrcCur;
        public required bool AdoptCurrency;
        public required bool HasGoldPrices;
        public required GoldPrices GoldPrices;
        public required DateOnly? GoldPricesUpdated;
        /// <summary>The payload's root "hashSchema" (null when missing or not an integer).</summary>
        public required int? HashSchema;
    }

    /// <summary>Max installments a rule/loan may still have (keeps monthly × count far inside long minor units).</summary>
    public const int MaxRemainingCount = 1200;

    private static bool Str(string? s) => s is not null;

    /// <summary>W06 money check: |x| ≤ 1e9 (so minor-unit sums stay far from long overflow), currency precision, sign rule.</summary>
    private static bool Amt(decimal x, string cur, bool positive = true, bool allowNegative = false)
    {
        if (Math.Abs(x) > Money.MaxAmount || Money.Round(x, cur) != x) return false;
        if (positive && !allowNegative) return x > 0;
        if (allowNegative) return x != 0 || !positive;
        return x >= 0;
    }
    private static bool OptAmt(decimal? x, string cur) => x is null || Amt(x.Value, cur, positive: false);

    private static bool ValidCategory(Category x, string cur) => x.Type is TxType.Expense or TxType.Income && x.Name is not null
        && Amt(x.Budget, cur, positive: false) && x.Kind is CategoryKind.Daily or CategoryKind.Monthly;
    private static bool ValidWallet(Wallet x, string cur) => Str(x.Name) && Enum.IsDefined(x.Kind)
        && Amt(x.OpeningBalance, cur, positive: false, allowNegative: true);
    private static bool ValidTx(Tx x, string cur)
    {
        if (!(Amt(x.Amount, cur) && x.Date != default && !string.IsNullOrEmpty(x.WalletId))) return false;
        if (x.Source is not null && !TxSources.All.Contains(x.Source)) return false;
        return x.Type == TxType.Transfer ? Str(x.ToWalletId) : x.Type is TxType.Expense or TxType.Income && Str(x.CatId);
    }
    private static bool ValidSmsSender(SmsSender x, string cur) => !string.IsNullOrWhiteSpace(x.SenderId) && Str(x.DisplayName)
        && !string.IsNullOrEmpty(x.WalletId);
    private static bool ValidCapture(PendingCapture x, string cur)
    {
        var c = string.IsNullOrEmpty(x.Currency) ? "" : x.Currency.ToUpperInvariant();
        return !string.IsNullOrEmpty(x.Fingerprint) && Str(x.Sender)
            && Money.Currencies.Contains(c) && Amt(x.Amount, c) && (x.Balance is null || Amt(x.Balance.Value, c, positive: false, allowNegative: true))
            && Enum.IsDefined(x.Direction) && Enum.IsDefined(x.Status) && x.OccurredAt != default
            && (x.Status is CaptureStatus.Pending or CaptureStatus.Dismissed || !string.IsNullOrEmpty(x.TxId));
    }
    private static bool ValidCaptureRule(CaptureRule x, string cur) => !string.IsNullOrWhiteSpace(x.MerchantPattern)
        && !string.IsNullOrEmpty(x.CatId) && Enum.IsDefined(x.Mode) && Enum.IsDefined(x.Match);
    private static bool ValidRecurring(Recurring x, string cur)
    {
        if (!(Amt(x.Amount, cur) && Enum.IsDefined(x.Freq) && x.NextDate != default && x.RemainingCount is null or (>= 0 and <= MaxRemainingCount)
              && !string.IsNullOrEmpty(x.WalletId))) return false;
        if (x.Freq == RecurrenceFreq.Monthly ? x.Day is < 1 or > 31 : x.Day is < 0 or > 6) return false;
        if (x.Freq == RecurrenceFreq.Biweekly && x.Anchor is null) return false;
        if (x.Anchor is DateOnly an && (x.Freq == RecurrenceFreq.Monthly || IsoDate.DayOfWeek(an) != x.Day)) return false;
        if (x.Variable && !(x.Kind == RecurringKind.Tx && x.Type == TxType.Income)) return false;
        return x.Kind == RecurringKind.Goal ? Str(x.GoalId) : x.Kind == RecurringKind.Tx && x.Type is TxType.Expense or TxType.Income && Str(x.CatId);
    }
    private static bool ValidGoal(Goal x, string cur) => Str(x.Name) && Amt(x.Target, cur) && (x.AutoMonthly is null || Amt(x.AutoMonthly.Value, cur));
    private static bool ValidGoalTx(GoalTx x, string cur) => !string.IsNullOrEmpty(x.GoalId) && x.Date != default
        && x.Amount != 0 && Amt(x.Amount, cur, positive: false, allowNegative: true);
    private static bool ValidDebt(Debt x, string cur) => Str(x.Person) && Enum.IsDefined(x.Direction) && Amt(x.Amount, cur) && x.Date != default;
    private static bool ValidDebtPayment(DebtPayment x, string cur) => !string.IsNullOrEmpty(x.DebtId) && Amt(x.Amount, cur) && x.Date != default;
    private static bool ValidLoan(Loan x, string cur) => Str(x.Name) && Amt(x.MonthlyPayment, cur) && x.TotalMonths is >= 1 and <= 600
        && x.StartDate != default && !string.IsNullOrEmpty(x.RecurringId);
    private static bool ValidAsset(Asset x, string cur) => Enum.IsDefined(x.Kind) && Str(x.Name) && OptAmt(x.PurchaseValue, cur)
        && (x.Kind == AssetKind.Gold
            ? x.Grams is decimal g && g > 0 && g < 1_000_000m && Money.Round(g, "JOD") == g && x.Karat is 24 or 21 or 18
            : x.Value is decimal v && Amt(v, cur, positive: false));

    private static void CheckAll<T>(List<T> list, string key, Func<T, string, bool> valid, string cur, Dictionary<string, HashSet<string>> seen) where T : SyncEntity
    {
        var ids = seen[key] = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < list.Count; i++)
        {
            var x = list[i];
            if (x is null || string.IsNullOrEmpty(x.Id) || !valid(x, cur)) throw Fail(ErrorCodes.Backup, $"{key}[{i}]");
            if (!ids.Add(x.Id)) throw Fail(ErrorCodes.Backup, $"{key}[{i}] duplicate id"); // W13
        }
    }

    /// <summary>Parses + fully validates; returns the migrated incoming state or throws err_backup/err_currency/err_newer_version. Never touches state.</summary>
    private static Payload ReadPayload(WafraState state, string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse((json ?? "").TrimStart('\uFEFF')); }
        catch (JsonException) { throw Fail(ErrorCodes.Backup, "json"); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("app", out var app) || app.ValueKind != JsonValueKind.String || app.GetString() != "wafra"
                || !root.TryGetProperty("version", out var ver) || ver.ValueKind != JsonValueKind.Number
                || !ver.TryGetDouble(out var v) || v < 1 || v > EnvelopeVersion
                || !root.TryGetProperty("state", out var st) || st.ValueKind != JsonValueKind.Object)
                throw Fail(ErrorCodes.Backup, "envelope");
            var hasGold = false;
            if (st.TryGetProperty("settings", out var se) && se.ValueKind != JsonValueKind.Null)
            {
                if (se.ValueKind != JsonValueKind.Object) throw Fail(ErrorCodes.Backup, "settings");
                if (se.TryGetProperty("members", out var mem) && mem.ValueKind is not (JsonValueKind.Null or JsonValueKind.Array))
                    throw Fail(ErrorCodes.Backup, "members");
                if (se.TryGetProperty("currency", out var cu) && cu.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
                    throw Fail(ErrorCodes.Backup, "currency");
                hasGold = se.TryGetProperty("goldPrices", out var gp) && gp.ValueKind == JsonValueKind.Object;
            }
            foreach (var k in CollectionKeys)
                if (st.TryGetProperty(k, out var arr) && arr.ValueKind is not (JsonValueKind.Null or JsonValueKind.Array))
                    throw Fail(ErrorCodes.Backup, k);

            WafraState src;
            try { src = WafraJson.DeserializeState(st) ?? throw Fail(ErrorCodes.Backup, "state"); }
            catch (JsonException e) { throw Fail(ErrorCodes.Backup, e.Path ?? "state"); }
            catch (InvalidOperationException) { throw Fail(ErrorCodes.Backup, "state"); }
            catch (FormatException) { throw Fail(ErrorCodes.Backup, "state"); }
            catch (OverflowException) { throw Fail(ErrorCodes.Backup, "state"); }

            var raw = src.Settings;
            var members = raw?.Members ?? new List<Member>();
            var memberIds = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < members.Count; i++)
            {
                if (members[i] is null || string.IsNullOrEmpty(members[i].Id) || members[i].Name is null) throw Fail(ErrorCodes.Backup, $"members[{i}]");
                if (!memberIds.Add(members[i].Id)) throw Fail(ErrorCodes.Backup, $"members[{i}] duplicate id"); // W13
            }

            // W05: the ledger currency is adopted only by a genuinely empty destination; otherwise a mismatch is refused.
            var srcCur = (string.IsNullOrEmpty(raw?.Currency) ? "JOD" : raw!.Currency).Trim().ToUpperInvariant();
            var adopt = false;
            if (srcCur != Cur(state).ToUpperInvariant())
            {
                if (!Money.Currencies.Contains(srcCur) || !CanChangeCurrency(state)) throw Fail(ErrorCodes.Currency);
                adopt = true;
            }
            var gold = raw?.GoldPrices?.Clone() ?? new GoldPrices();
            if (!Amt(gold.K24, srcCur, positive: false) || !Amt(gold.K21, srcCur, positive: false) || !Amt(gold.K18, srcCur, positive: false))
                throw Fail(ErrorCodes.Backup, "goldPrices");
            var p = new Payload
            {
                Src = src, Members = members.ToList(), SrcCur = srcCur, AdoptCurrency = adopt,
                HasGoldPrices = hasGold, GoldPrices = gold, GoldPricesUpdated = raw?.GoldPricesUpdated,
                HashSchema = root.TryGetProperty("hashSchema", out var hs) && hs.ValueKind == JsonValueKind.Number && hs.TryGetInt32(out var hsv) ? hsv : null,
            };
            var hadMembers = members.Count > 0;
            foreach (var (k, list) in new (string, System.Collections.IList?)[] { ("categories", src.Categories), ("wallets", src.Wallets),
                ("tx", src.Tx), ("recurring", src.Recurring), ("goals", src.Goals), ("goalTx", src.GoalTx), ("debts", src.Debts),
                ("debtPayments", src.DebtPayments), ("loans", src.Loans), ("assets", src.Assets), ("smsSenders", src.SmsSenders),
                ("pendingCaptures", src.PendingCaptures), ("captureRules", src.CaptureRules) })
                if (list is not null) for (var i = 0; i < list.Count; i++) if (list[i] is null) throw Fail(ErrorCodes.Backup, $"{k}[{i}]");

            MigrateInto(src, false); // W08: a newer state schema inside the envelope → err_newer_version
            if (!hadMembers) src.Settings.Members = new();

            var seen = new Dictionary<string, HashSet<string>>();
            CheckAll(src.Categories, "categories", ValidCategory, srcCur, seen);
            CheckAll(src.Wallets, "wallets", ValidWallet, srcCur, seen);
            CheckAll(src.Tx, "tx", ValidTx, srcCur, seen);
            CheckAll(src.Recurring, "recurring", ValidRecurring, srcCur, seen);
            CheckAll(src.Goals, "goals", ValidGoal, srcCur, seen);
            CheckAll(src.GoalTx, "goalTx", ValidGoalTx, srcCur, seen);
            CheckAll(src.Debts, "debts", ValidDebt, srcCur, seen);
            CheckAll(src.DebtPayments, "debtPayments", ValidDebtPayment, srcCur, seen);
            CheckAll(src.Loans, "loans", ValidLoan, srcCur, seen);
            CheckAll(src.Assets, "assets", ValidAsset, srcCur, seen);
            CheckAll(src.SmsSenders, "smsSenders", ValidSmsSender, srcCur, seen);
            CheckAll(src.PendingCaptures, "pendingCaptures", ValidCapture, srcCur, seen);
            CheckAll(src.CaptureRules, "captureRules", ValidCaptureRule, srcCur, seen);

            // referential integrity against incoming ∪ local (W07: also recurring wallets, loan and optional wallet refs)
            bool Has<T>(string key, List<T> local, string? id) where T : SyncEntity =>
                id is not null && (seen[key].Contains(id) || FindAny(local, id) is not null);
            bool HasWallet(string? id) => Has("wallets", state.Wallets, id);
            bool OptWallet(string? id) => string.IsNullOrEmpty(id) || HasWallet(id);
            bool HasCat(string? id) => Has("categories", state.Categories, id);
            bool HasGoal(string? id) => Has("goals", state.Goals, id);
            for (var i = 0; i < src.Tx.Count; i++)
            {
                var t = src.Tx[i];
                if (!HasWallet(t.WalletId) || (t.Type == TxType.Transfer ? !HasWallet(t.ToWalletId) : !HasCat(t.CatId))) throw Fail(ErrorCodes.Backup, $"tx[{i}]");
            }
            for (var i = 0; i < src.Recurring.Count; i++)
            {
                var r = src.Recurring[i];
                if (!HasWallet(r.WalletId) || (r.Kind == RecurringKind.Goal ? !HasGoal(r.GoalId) : !HasCat(r.CatId))) throw Fail(ErrorCodes.Backup, $"recurring[{i}]");
            }
            for (var i = 0; i < src.Goals.Count; i++) if (!OptWallet(src.Goals[i].WalletId)) throw Fail(ErrorCodes.Backup, $"goals[{i}]");
            for (var i = 0; i < src.GoalTx.Count; i++)
                if (!HasGoal(src.GoalTx[i].GoalId) || !OptWallet(src.GoalTx[i].WalletId)) throw Fail(ErrorCodes.Backup, $"goalTx[{i}]");
            for (var i = 0; i < src.Debts.Count; i++) if (!OptWallet(src.Debts[i].WalletId)) throw Fail(ErrorCodes.Backup, $"debts[{i}]");
            for (var i = 0; i < src.DebtPayments.Count; i++)
                if (!Has("debts", state.Debts, src.DebtPayments[i].DebtId) || !OptWallet(src.DebtPayments[i].WalletId)) throw Fail(ErrorCodes.Backup, $"debtPayments[{i}]");
            for (var i = 0; i < src.Loans.Count; i++)
            {
                var l = src.Loans[i];
                if (!Has("recurring", state.Recurring, l.RecurringId) || !OptWallet(l.WalletId) || (!string.IsNullOrEmpty(l.CatId) && !HasCat(l.CatId)))
                    throw Fail(ErrorCodes.Backup, $"loans[{i}]");
            }
            for (var i = 0; i < src.SmsSenders.Count; i++) if (!HasWallet(src.SmsSenders[i].WalletId)) throw Fail(ErrorCodes.Backup, $"smsSenders[{i}]");
            for (var i = 0; i < src.PendingCaptures.Count; i++)
            {
                var x = src.PendingCaptures[i];
                if (!OptWallet(x.WalletId) || (!string.IsNullOrEmpty(x.SuggestedCatId) && !HasCat(x.SuggestedCatId))
                    || (!string.IsNullOrEmpty(x.TxId) && !Has("tx", state.Tx, x.TxId)))
                    throw Fail(ErrorCodes.Backup, $"pendingCaptures[{i}]");
            }
            for (var i = 0; i < src.CaptureRules.Count; i++)
                if (!HasCat(src.CaptureRules[i].CatId) || !OptWallet(src.CaptureRules[i].WalletId)) throw Fail(ErrorCodes.Backup, $"captureRules[{i}]");
            return p;
        }
    }

    /// <summary>
    /// W22/W33: reconciles merged recurring rules by occurrence identity. Schedule config (Freq/Day/Anchor/StartsOn/Amount) comes
    /// from the LWW winner as a whole; posting progress is rebuilt from the posted occurrence ids rec_&lt;ruleId&gt;_&lt;date&gt;
    /// (Tx/GoalTx, live or deleted) — never from a max-date watermark:
    /// <list type="bullet">
    /// <item>NextDate = the first occurrence of the WINNER's schedule that is ≥ the winner's own NextDate and not yet posted.</item>
    /// <item>RemainingCount = winner's RemainingCount − (posts in the merged ledger that the ledger the winner came from did not have).
    /// Each device keeps RemainingCount in step with its own posts (every post — on either phase, live or deleted — consumed one
    /// installment where it was made), so only posts the winner never saw are subtracted, exactly once: nothing the winner already
    /// counted is counted again, and merging the same export again changes nothing. 0 → inactive. Phase changes therefore need no
    /// effective date: an old-phase post consumes an installment iff the winner had not seen it.</item>
    /// </list>
    /// </summary>
    private static void ReconcileRecurringCursors(WafraState merged, IReadOnlyDictionary<string, HashSet<DateOnly>> winnerSidePosts)
    {
        if (winnerSidePosts.Count == 0) return;
        var mergedPosts = PostedOccurrences(merged, winnerSidePosts.Keys);
        foreach (var r in merged.Recurring)
        {
            if (!winnerSidePosts.TryGetValue(r.Id, out var before) || r.NextDate == default) continue;
            var all = mergedPosts.GetValueOrDefault(r.Id) ?? new HashSet<DateOnly>();
            var d = FirstOccurrence(r.Freq, r.Day, r.NextDate, r.Anchor);
            for (var guard = 0; all.Contains(d) && guard < 2000; guard++) d = NextOccurrence(r.Freq, r.Day, d);
            r.NextDate = d;
            if (r.RemainingCount is int rem)
            {
                var unseen = all.Count(p => !before.Contains(p));
                if (unseen > 0)
                {
                    r.RemainingCount = Math.Max(0, rem - unseen);
                    if (r.RemainingCount == 0) r.Active = false;
                }
            }
        }
    }

    /// <summary>Posted occurrence dates per rule (ids rec_&lt;ruleId&gt;_&lt;date&gt; linked to the rule, live or deleted).</summary>
    private static Dictionary<string, HashSet<DateOnly>> PostedOccurrences(WafraState s, IEnumerable<string> ruleIds) =>
        PostedOccurrences(s.Tx.Select(t => (t.Id, t.RecurringId)).Concat(s.GoalTx.Select(g => (g.Id, g.RecurringId))), ruleIds);

    private static Dictionary<string, HashSet<DateOnly>> PostedOccurrences(IEnumerable<(string Id, string? RecurringId)> records, IEnumerable<string> ruleIds)
    {
        var res = ruleIds.Distinct(StringComparer.Ordinal).ToDictionary(id => id, _ => new HashSet<DateOnly>(), StringComparer.Ordinal);
        foreach (var (id, rid) in records)
        {
            if (rid is null || !res.TryGetValue(rid, out var set)) continue;
            var prefix = "rec_" + rid + "_";
            if (id.StartsWith(prefix, StringComparison.Ordinal) && IsoDate.TryParse(id[prefix.Length..], out var d)) set.Add(d);
        }
        return res;
    }

    /// <summary>W21: the LWW version of a record — (UpdatedAt, DeviceId); two reads of a record are the same version iff equal.
    /// Order versions with CompareVersion.</summary>
    public static (DateTimeOffset UpdatedAt, string DeviceId) EntityVersion(SyncEntity e) => (e.UpdatedAt, e.DeviceId ?? "");

    /// <summary>
    /// LWW order: UpdatedAt, then DeviceId (ordinal), then (W45 remainder) the content: two records with the same version but
    /// different content (e.g. exports reconciled by an older build that stamped the legacy DeviceId "reconcile") are ordered by
    /// ContentHash, higher wins, so every device picks the same winner whichever side merges. Equal content → 0 (no-op).
    /// &gt; 0 when a is newer.
    /// </summary>
    public static int CompareVersion(SyncEntity a, SyncEntity b)
    {
        var c = a.UpdatedAt.CompareTo(b.UpdatedAt);
        if (c != 0) return c;
        c = string.CompareOrdinal(a.DeviceId ?? "", b.DeviceId ?? "");
        if (c != 0 || ReferenceEquals(a, b)) return c;
        return string.CompareOrdinal(ContentHash(a), ContentHash(b));
    }

    /// <summary>
    /// Merge order. Household merge (two live ledgers converging): full CompareVersion, including the W45 content tie-break.
    /// Restore (ImportJson of a backup): only the stamp (UpdatedAt, DeviceId), so an equal stamp keeps its documented meaning
    /// "the backup's copy wins": e.g. unversioned JS-prototype records (MinValue, "") must restore their own content, not
    /// whichever copy has the higher hash.
    /// </summary>
    private static int MergeCompare(SyncEntity incoming, SyncEntity mine, bool household)
    {
        if (household) return CompareVersion(incoming, mine);
        var c = incoming.UpdatedAt.CompareTo(mine.UpdatedAt);
        return c != 0 ? c : string.CompareOrdinal(incoming.DeviceId ?? "", mine.DeviceId ?? "");
    }

    /// <summary>
    /// W45 / review-8: stable content hash of a record — lowercase hex SHA-256 of <see cref="ContentCanonicalJson"/> (UTF-8).
    /// Two devices must compute the same hash for the same content whatever their culture, .NET version or build, so the
    /// canonical form depends only on the JSON VALUES, never on serializer formatting:
    /// <list type="bullet">
    /// <item>object keys sorted ordinally at every level; compact (no whitespace);</item>
    /// <item>numbers parsed invariantly and normalized (3.50 → 3.5, 1.0 → 1, -0 → 0); only digits, '-', '.' are emitted;</item>
    /// <item>strings escaped by this method, not by a runtime encoder: only '"', '\' and U+0000–U+001F (as \u00xx, lowercase);
    /// every other character (Arabic, emoji, '&lt;', '+', ...) is written raw;</item>
    /// <item>W54: only ABSENT/null properties are omitted; 0, false, "", [] and {} are kept, because null and the type default
    /// can mean different things (Recurring.RemainingCount null = forever, 0 = stop; PendingCapture.Balance null = unknown,
    /// 0 = zero; Asset.PurchaseValue null = unknown, 0 = free);</item>
    /// <item>the record is first normalized by one JSON round trip through its own type, so a value that the reading side
    /// replaces by an initializer (e.g. Note null → "", Loan.CatId null → "cat_loan") hashes the same on the exporting and the
    /// importing device;</item>
    /// <item>forward compatibility (hash schema v1): a property added later must be absent from the JSON of a freshly
    /// constructed record (nullable with a null default, or JsonIgnore WhenWritingDefault), so records that don't use it keep
    /// their hash on old and new builds. Enforced by Review9Tests.HashSchemaV1_PropertyListIsPinned;</item>
    /// <item>the version fields updatedAt and deviceId are excluded (the hash only breaks ties where both are equal).</item>
    /// </list>
    /// Enum names are pinned with JsonStringEnumMemberName, dates are invariant 'yyyy-MM-dd'. Pinned by a literal-hash test.
    /// </summary>
    /// <summary>
    /// W56: version of the merge format = of <see cref="ContentCanonicalJson"/>. Written as "hashSchema" into every export
    /// (backup and household file); household merge refuses any other value (err_merge_version), because builds with different
    /// canonical forms can pick different winners for equal-version records and silently disagree on money.
    /// RULE: any change to ContentCanonicalJson (or to what it hashes) MUST bump this constant AND re-pin the literal hash in
    /// Review8Tests (which asserts the pinned hash belongs to this schema). History: 1 = review-7/8 builds (unshipped),
    /// 2 = W54 (only null omitted, round-trip normalized).
    /// </summary>
    public const int HashSchemaVersion = 2;

    /// <summary>
    /// W56 (review-11): version of the export ENVELOPE {app, version, exported, hashSchema, state}. 3 = carries hashSchema.
    /// Every reader before it (.NET f7a8885 / 477a8cf and the JS prototype before review 11) accepts only envelope versions
    /// 1..2 (v &lt; 1 || v &gt; StateVersion → err_backup), so it REFUSES these files instead of merging them with its own,
    /// different content tie-break. This reader restores envelopes 1..EnvelopeVersion; household merge additionally requires
    /// hashSchema == HashSchemaVersion. Separate from StateVersion (state.version, the ledger schema, still 2).
    /// RULE: if a future change must stop older readers from merging, bump this too (their check is v &gt; their own max).
    /// </summary>
    public const int EnvelopeVersion = 3;

    public static string ContentHash(SyncEntity e) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(ContentCanonicalJson(e))));

    /// <summary>The canonical JSON that <see cref="ContentHash"/> hashes (see there for the rules).</summary>
    public static string ContentCanonicalJson(SyncEntity e)
    {
        var type = e.GetType();
        var normalized = JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(e, type, WafraJson.Options), type, WafraJson.Options)!;
        using var doc = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(normalized, type, WafraJson.Options));
        var sb = new StringBuilder();
        WriteCanonical(doc.RootElement, sb, topLevel: true);
        return sb.ToString();
    }

    private static readonly string[] VersionKeys = { "updatedAt", "deviceId" };

    private static void WriteCanonical(JsonElement v, StringBuilder sb, bool topLevel = false)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.Object:
                sb.Append('{');
                var first = true;
                foreach (var p in v.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (p.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined || (topLevel && VersionKeys.Contains(p.Name))) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    WriteCanonicalString(p.Name, sb);
                    sb.Append(':');
                    WriteCanonical(p.Value, sb);
                }
                sb.Append('}');
                break;
            case JsonValueKind.Array:
                sb.Append('[');
                var i = 0;
                foreach (var x in v.EnumerateArray()) { if (i++ > 0) sb.Append(','); WriteCanonical(x, sb); }
                sb.Append(']');
                break;
            case JsonValueKind.String: WriteCanonicalString(v.GetString()!, sb); break;
            case JsonValueKind.Number: sb.Append(CanonicalNumber(v.GetRawText())); break;
            case JsonValueKind.True: sb.Append("true"); break;
            case JsonValueKind.False: sb.Append("false"); break;
            default: sb.Append("null"); break;
        }
    }

    /// <summary>Invariant, scale-free decimal text: "3.50" → "3.5", "1.0" → "1", "-0.00" → "0", "1e2" → "100".</summary>
    private static string CanonicalNumber(string raw)
    {
        if (!decimal.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d))
            return raw.ToLowerInvariant(); // outside decimal range: not produced by any Wafra entity
        if (d == 0m) return "0";
        d /= 1.0000000000000000000000000000m; // drops trailing zeros (normalizes the decimal scale)
        return d.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void WriteCanonicalString(string s, StringBuilder sb)
    {
        sb.Append('"');
        foreach (var ch in s)
        {
            if (ch == '"') sb.Append("\\\"");
            else if (ch == '\\') sb.Append("\\\\");
            else if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
            else sb.Append(ch);
        }
        sb.Append('"');
    }

    private static void MergeList<T>(List<T> local, List<T> incoming, bool household, ref int added, ref int updated) where T : SyncEntity
    {
        foreach (var item in incoming)
        {
            var i = local.FindIndex(x => x.Id == item.Id);
            if (i < 0) { local.Add(item); added++; continue; }
            var mine = local[i];
            var cmp = MergeCompare(item, mine, household);
            if (household ? cmp <= 0 : cmp < 0) continue;
            local[i] = item; updated++; // recurring cursors are reconciled after the merge (W22: ReconcileRecurringCursors)
        }
    }

    private static ImportResult MergeInto(WafraState state, Payload p, bool household)
    {
        int added = 0, updated = 0;
        var src = p.Src;
        // W33: for every incoming rule, the posts known on the side whose version will win (captured before the lists change)
        var ruleIds = src.Recurring.Select(r => r.Id).ToList();
        var localPosts = PostedOccurrences(state, ruleIds);
        var incomingPosts = PostedOccurrences(src, ruleIds);
        var winnerSide = new Dictionary<string, HashSet<DateOnly>>(StringComparer.Ordinal);
        foreach (var r in src.Recurring)
        {
            var mine = FindAny(state.Recurring, r.Id);
            var cmp = mine is null ? 1 : MergeCompare(r, mine, household);
            winnerSide[r.Id] = (household ? cmp > 0 : cmp >= 0) ? incomingPosts[r.Id] : localPosts[r.Id];
        }
        MergeList(state.Categories, src.Categories, household, ref added, ref updated);
        MergeList(state.Wallets, src.Wallets, household, ref added, ref updated);
        MergeList(state.Tx, src.Tx, household, ref added, ref updated);
        MergeList(state.Recurring, src.Recurring, household, ref added, ref updated);
        MergeList(state.Goals, src.Goals, household, ref added, ref updated);
        MergeList(state.GoalTx, src.GoalTx, household, ref added, ref updated);
        MergeList(state.Debts, src.Debts, household, ref added, ref updated);
        MergeList(state.DebtPayments, src.DebtPayments, household, ref added, ref updated);
        MergeList(state.Loans, src.Loans, household, ref added, ref updated);
        MergeList(state.Assets, src.Assets, household, ref added, ref updated);
        MergeList(state.SmsSenders, src.SmsSenders, household, ref added, ref updated);
        MergeList(state.PendingCaptures, src.PendingCaptures, household, ref added, ref updated);
        MergeList(state.CaptureRules, src.CaptureRules, household, ref added, ref updated);
        ReconcileRecurringCursors(state, winnerSide);
        var ls = state.Settings;
        foreach (var m in p.Members)
        {
            var mine = FindAny(ls.Members, m.Id);
            if (mine is null) { ls.Members.Add(new Member { Id = m.Id, Name = m.Name, UpdatedAt = m.UpdatedAt, DeviceId = m.DeviceId, Deleted = m.Deleted }); continue; }
            var cmp = MergeCompare(m, mine, household);
            if (household ? cmp <= 0 : cmp < 0) continue;
            mine.Name = m.Name; mine.UpdatedAt = m.UpdatedAt; mine.DeviceId = m.DeviceId; mine.Deleted = m.Deleted;
        }
        if (Find(ls.Members, ls.CurrentMemberId) is null && Live(ls.Members).FirstOrDefault() is Member first) ls.CurrentMemberId = first.Id;
        if (p.HasGoldPrices && p.GoldPricesUpdated is DateOnly gu && (ls.GoldPricesUpdated is null || gu > ls.GoldPricesUpdated))
        {
            ls.GoldPrices = p.GoldPrices.Clone(); ls.GoldPricesUpdated = gu;
        }
        if (p.AdoptCurrency) ls.Currency = p.SrcCur;
        return new ImportResult(added, updated);
    }

    /// <summary>
    /// W06: merge into a deep-copied draft, recompute every balance/summary/net worth with overflow-checked arithmetic,
    /// and only then commit to <paramref name="state"/>. Any failure leaves state untouched.
    /// </summary>
    private ImportResult MergeChecked(WafraState state, string json, bool household)
    {
        var p = ReadPayload(state, json);
        // W56: household merge uses the content tie-break, so both sides must canonicalize identically. Restore does not
        // (an equal stamp takes the backup's copy), so any schema may be restored.
        if (household && p.HashSchema != HashSchemaVersion)
            throw Fail(ErrorCodes.MergeVersion, p.HashSchema is int h ? $"hashSchema {h}, expected {HashSchemaVersion}" : "hashSchema missing");
        var draft = WafraJson.Clone(state);
        var res = MergeInto(draft, p, household);
        ReconcileVariableConfirmations(draft); // W40/W43: one live confirmation per (variable rule, occurrence), deterministic version
        try
        {
            NetWorth(draft);
            foreach (var w in draft.Wallets) if (!w.Deleted) WalletBalance(draft, w.Id);
            foreach (var month in Live(draft.Tx).Select(t => new DateOnly(t.Date.Year, t.Date.Month, 1)).Distinct()) MonthSummary(draft, month);
            DebtsSummary(draft);
            foreach (var g in Live(draft.Goals)) GoalProgress(draft, g.Id);
            SafeToSpendToday(draft, Today);
        }
        catch (OverflowException) { throw Fail(ErrorCodes.Backup, "overflow"); }
        state.Categories = draft.Categories; state.Wallets = draft.Wallets; state.Tx = draft.Tx; state.Recurring = draft.Recurring;
        state.Goals = draft.Goals; state.GoalTx = draft.GoalTx; state.Debts = draft.Debts; state.DebtPayments = draft.DebtPayments;
        state.Loans = draft.Loans; state.Assets = draft.Assets;
        state.SmsSenders = draft.SmsSenders; state.PendingCaptures = draft.PendingCaptures; state.CaptureRules = draft.CaptureRules;
        var ls = state.Settings; var ds = draft.Settings;
        ls.Members = ds.Members; ls.CurrentMemberId = ds.CurrentMemberId; ls.GoldPrices = ds.GoldPrices;
        ls.GoldPricesUpdated = ds.GoldPricesUpdated; ls.Currency = ds.Currency;
        return res;
    }

    /// <summary>
    /// Restore a backup (v1 or v2 JSON, from C# or the JS prototype). The WHOLE payload is validated first (shapes, types,
    /// every monetary field's sign/precision/range, references, duplicate ids) and the merged result is recomputed with
    /// overflow-checked arithmetic; any problem → err_backup (Detail e.g. "tx[5] duplicate id") and state is untouched.
    /// Merge by id: incoming wins unless older by UpdatedAt (recurring rules never rewind NextDate). Members merged, newer
    /// gold prices adopted. Currency: a different currency is adopted only by an empty ledger (CanChangeCurrency), else
    /// err_currency. A newer schema → err_newer_version.
    /// </summary>
    public ImportResult ImportJson(WafraState state, string json) => MergeChecked(state, json, household: false);

    /// <summary>
    /// Household sync: same validation as ImportJson, then per-record last-write-wins (UpdatedAt, tie → DeviceId ordinal;
    /// exact tie keeps the local copy). Tombstones propagate. Idempotent.
    /// </summary>
    public ImportResult MergeHousehold(WafraState state, string json) => MergeChecked(state, json, household: true);

    /// <summary>Physically removes soft-deleted records whose UpdatedAt is older than olderThan. Returns how many were removed.</summary>
    public static int Purge(WafraState state, DateTimeOffset olderThan)
    {
        bool Old(SyncEntity x) => x.Deleted && x.UpdatedAt < olderThan;
        return state.Settings.Members.RemoveAll(Old) + state.Categories.RemoveAll(Old) + state.Wallets.RemoveAll(Old)
            + state.Tx.RemoveAll(Old) + state.Recurring.RemoveAll(Old) + state.Goals.RemoveAll(Old) + state.GoalTx.RemoveAll(Old)
            + state.Debts.RemoveAll(Old) + state.DebtPayments.RemoveAll(Old) + state.Loans.RemoveAll(Old) + state.Assets.RemoveAll(Old)
            + state.SmsSenders.RemoveAll(Old) + state.PendingCaptures.RemoveAll(Old) + state.CaptureRules.RemoveAll(Old);
    }

    // ================================================================ csv
    private static string CsvCell(string? v)
    {
        var s = v ?? "";
        if (s.Length > 0 && s[0] is '=' or '+' or '-' or '@' or '\t' or '\r') s = "'" + s; // formula-injection guard
        return s.IndexOfAny(new[] { '"', ',', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    /// <summary>date,type,category,amount,note sorted by date; bounds inclusive; transfers show "From → To"; CRLF; no BOM.</summary>
    public static string ToCsv(WafraState state, DateOnly? from = null, DateOnly? to = null)
    {
        var c = Cur(state);
        var rows = Live(state.Tx).Where(t => (from is null || t.Date >= from) && (to is null || t.Date <= to)).OrderBy(t => t.Date);
        var sb = new StringBuilder("date,type,category,amount,note\r\n");
        foreach (var t in rows)
        {
            var cat = t.Type == TxType.Transfer
                ? (FindAny(state.Wallets, t.WalletId)?.Name ?? "") + " → " + (FindAny(state.Wallets, t.ToWalletId)?.Name ?? "")
                : CategoryName(state, t.CatId);
            var type = t.Type switch { TxType.Income => "income", TxType.Transfer => "transfer", _ => "expense" };
            sb.Append(string.Join(",", new[] { t.Date.ToIso(), type, cat, Money.Format(t.Amount, c), t.Note }.Select(CsvCell))).Append("\r\n");
        }
        return sb.ToString();
    }

    // ================================================================ demo
    private static Func<double> Mulberry32(uint seed) => () =>
    {
        seed = unchecked(seed + 0x6D2B79F5);
        var t = seed;
        t = unchecked((t ^ (t >> 15)) * (t | 1));
        t ^= unchecked(t + (t ^ (t >> 7)) * (t | 61));
        return (t ^ (t >> 14)) / 4294967296.0;
    };

    /// <summary>
    /// Demo for a married couple in Amman (Omar &amp; Sara), from the 1st of the month two months back to today.
    /// Deterministic demo_* ids (same ids and amounts as the JS prototype; loading twice adds nothing).
    /// Returns counts added per collection.
    /// </summary>
    public Dictionary<string, int> LoadDemo(WafraState state, DateOnly? today = null)
    {
        var t0 = today ?? Today;
        Migrate(state);
        var c = Cur(state); var ar = state.Settings.Lang != "en";
        string L(string en, string a) => ar ? a : en;
        decimal R(decimal x) => Money.Round(x, c);
        var fresh = !state.Tx.Any();
        int[] Counts() => new[] { state.Categories.Count, state.Wallets.Count, state.Tx.Count, state.Recurring.Count, state.Goals.Count,
            state.GoalTx.Count, state.Debts.Count, state.DebtPayments.Count, state.Loans.Count, state.Assets.Count,
            state.SmsSenders.Count, state.PendingCaptures.Count, state.CaptureRules.Count };
        var before = Counts();
        var from = IsoDate.MonthRange(t0.AddMonths(-2)).From;
        var s = state.Settings;

        if (fresh) s.Members = new();
        foreach (var (id, name) in new[] { ("demo_m_omar", L("Omar", "عمر")), ("demo_m_sara", L("Sara", "سارة")) })
            if (FindAny(s.Members, id) is null) AddRecord(state, s.Members, new Member { Id = id, Name = name });
        if (fresh || Find(s.Members, s.CurrentMemberId) is null) s.CurrentMemberId = "demo_m_omar";
        const string OMAR = "demo_m_omar", SARA = "demo_m_sara";

        var bank = FindAny(state.Wallets, "w_bank");
        if (bank is null) bank = AddRecord(state, state.Wallets, new Wallet { Id = "w_bank", Name = "", Kind = WalletKind.Bank, Icon = "🏦" });
        if (fresh)
        {
            bank.Name = L("Arab Bank", "البنك العربي"); bank.Archived = false;
            if (bank.OpeningBalance == 0) bank.OpeningBalance = R(1350);
            Touch(state, bank);
        }
        var cash = FindAny(state.Wallets, "w_cash");
        if (cash is null) cash = AddRecord(state, state.Wallets, new Wallet { Id = "w_cash", Name = L("Cash", "نقدي"), Kind = WalletKind.Cash, Icon = "💵" });
        if (fresh && cash.OpeningBalance == 0) { cash.OpeningBalance = R(45); Touch(state, cash); }
        if (FindAny(state.Wallets, "demo_w_cliq") is null)
            AddRecord(state, state.Wallets, new Wallet { Id = "demo_w_cliq", Name = L("CliQ wallet", "محفظة كليك"), Kind = WalletKind.Ewallet, OpeningBalance = R(15), Icon = "📱" });

        foreach (var cat in DefaultCategories()) if (FindAny(state.Categories, cat.Id) is null) AddRecord(state, state.Categories, cat);
        var budgets = new (string, decimal)[] { ("cat_groceries", 170), ("cat_fastfood", 35), ("cat_coffee", 25), ("cat_transport", 40),
            ("cat_bills", 60), ("cat_rent", 250), ("cat_loan", 180), ("cat_subs", 10), ("cat_shopping", 35), ("cat_health", 15),
            ("cat_family", 30), ("cat_entertainment", 25) };
        foreach (var (id, b) in budgets)
        {
            var cat = GetCategory(state, id);
            if (cat is not null && cat.Budget == 0) { cat.Budget = R(b); Touch(state, cat); }
        }

        s.GoldPrices = new GoldPrices { K24 = R(93.5m), K21 = R(81.8m), K18 = R(70.1m) };
        s.GoldPricesUpdated = t0;

        var created = IsoDate.LocalNoonStamp(from);
        foreach (var (id, name, icon, target, deadline, auto) in new (string, string, string, decimal, DateOnly?, decimal?)[]
        {
            ("demo_goal_laptop", L("Laptop", "لابتوب"), "💻", 600, t0.AddMonths(2), null),
            ("demo_goal_hajj", L("Hajj / Umrah fund", "صندوق الحج والعمرة"), "🕋", 3500, t0.AddMonths(24), null),
            ("demo_goal_emergency", L("Emergency fund", "صندوق الطوارئ"), "☂️", 2000, null, 50),
        })
        {
            if (FindAny(state.Goals, id) is not null) continue;
            AddRecord(state, state.Goals, new Goal { Id = id, Name = name, Icon = icon, Target = R(target), Created = created,
                WalletId = "w_bank", Deadline = deadline, AutoMonthly = auto is decimal a ? R(a) : null });
        }
        foreach (var (id, goalId, amount, date) in new (string, string, decimal, DateOnly)[]
        {
            ("demo_gtx_laptop_1", "demo_goal_laptop", 70, from.AddDays(3)), ("demo_gtx_laptop_2", "demo_goal_laptop", 50, from.AddDays(33)),
            ("demo_gtx_hajj_1", "demo_goal_hajj", 300, from.AddDays(1)), ("demo_gtx_hajj_2", "demo_goal_hajj", 100, from.AddDays(31)),
        })
            if (date <= t0 && FindAny(state.GoalTx, id) is null)
                AddRecord(state, state.GoalTx, new GoalTx { Id = id, GoalId = goalId, Amount = R(amount), Date = date,
                    Note = L("Saved from salary", "توفير من الراتب"), WalletId = "w_bank" });

        foreach (var r in new[]
        {
            new Recurring { Id = "demo_rec_salary_omar", Type = TxType.Income, CatId = "cat_salary", Amount = 650, Day = 1, MemberId = OMAR, Note = L("Omar salary", "راتب عمر") },
            new Recurring { Id = "demo_rec_salary_sara", Type = TxType.Income, CatId = "cat_salary", Amount = 480, Day = 1, MemberId = SARA, Note = L("Sara salary", "راتب سارة") },
            new Recurring { Id = "demo_rec_rent", Type = TxType.Expense, CatId = "cat_rent", Amount = 250, Day = 2, MemberId = OMAR, Note = L("Apartment rent", "إيجار الشقة") },
            new Recurring { Id = "demo_rec_internet", Type = TxType.Expense, CatId = "cat_bills", Amount = 25, Day = 10, MemberId = SARA, Note = L("Home fiber internet", "إنترنت فايبر للبيت") },
            new Recurring { Id = "demo_rec_emergency", Kind = RecurringKind.Goal, GoalId = "demo_goal_emergency", Amount = 50, Day = 2, Note = L("Emergency fund", "صندوق الطوارئ") },
        })
        {
            if (FindAny(state.Recurring, r.Id) is not null) continue;
            r.Amount = R(r.Amount); r.Freq = RecurrenceFreq.Monthly; r.WalletId = "w_bank";
            r.NextDate = FirstOccurrence(RecurrenceFreq.Monthly, r.Day, from); r.RemainingCount = null; r.Active = true;
            AddRecord(state, state.Recurring, r);
        }

        if (FindAny(state.Loans, "demo_loan_car") is null)
        {
            var ls = from.AddMonths(-10);
            var loanStart = new DateOnly(ls.Year, ls.Month, 5);
            var nd = loanStart; var paid = 0;
            while (nd < from) { paid++; nd = NextOccurrence(RecurrenceFreq.Monthly, 5, nd); }
            AddRecord(state, state.Recurring, new Recurring { Id = "demo_rec_car", Kind = RecurringKind.Tx, Type = TxType.Expense,
                CatId = "cat_loan", Amount = R(180), Note = L("Car loan installment", "قسط السيارة"), Freq = RecurrenceFreq.Monthly, Day = 5,
                WalletId = "w_bank", MemberId = OMAR, NextDate = nd, RemainingCount = 48 - paid, Active = true, LoanId = "demo_loan_car" });
            AddRecord(state, state.Loans, new Loan { Id = "demo_loan_car", Name = L("Car loan", "قرض السيارة"), Lender = L("Arab Bank", "البنك العربي"),
                MonthlyPayment = R(180), TotalMonths = 48, StartDate = loanStart, WalletId = "w_bank", CatId = "cat_loan", RecurringId = "demo_rec_car" });
        }
        PostDueRecurring(state, t0);

        var rnd = Mulberry32(Fnv1a("demo" + t0.ToIso()));
        decimal Amt(double lo, double hi) => R((decimal)(JsRound((lo + rnd() * (hi - lo)) * 20) / 20));
        string Pick(params string[] arr) => arr[(int)Math.Floor(rnd() * arr.Length)];
        string Who() => rnd() < 0.55 ? OMAR : SARA;
        var n = 0;
        void Put(DateOnly date, string catId, decimal amount, string note, string walletId, string? memberId = null)
        {
            AddTx(state, new TxInput { Id = "demo_tx_" + date.ToIso() + "_" + (n++), Type = TxType.Expense, Amount = amount, CatId = catId,
                Note = note, Date = date, WalletId = walletId, MemberId = memberId ?? Who() });
        }
        void Move(DateOnly date, string fromW, string toW, decimal amount, string note, string memberId)
        {
            AddTransfer(state, new TransferInput { Id = "demo_tr_" + date.ToIso() + "_" + (n++), FromWalletId = fromW, ToWalletId = toW,
                Amount = amount, Date = date, Note = note, MemberId = memberId });
        }
        for (var d = from; d <= t0; d = d.AddDays(1))
        {
            n = 0;
            var dow = IsoDate.DayOfWeek(d); var dom = d.Day; // Jordan work week: Sun(0)–Thu(4); weekend Fri(5)/Sat(6)
            if (dom == 3 || dom == 17) Move(d, "w_bank", "w_cash", R(100), L("ATM withdrawal", "سحب من الصراف"), OMAR);
            if (dom == 4) Move(d, "w_bank", "demo_w_cliq", R(30), L("Top-up CliQ", "تعبئة كليك"), SARA);
            if (dow == 5 || dow == 2) Put(d, "cat_groceries", Amt(12, 26), Pick(L("Supermarket", "مشتريات السوبرماركت"), L("Vegetables & fruit", "خضار وفواكه"), L("Weekly groceries", "مقاضي الأسبوع")), "w_bank");
            if (rnd() < 0.3) Put(d, "cat_fastfood", Amt(2, 5.5), Pick(L("Falafel & hummus", "فلافل وحمص"), L("Shawarma", "شاورما"), L("Mansaf sandwich", "ساندويش"), L("Zinger meal", "وجبة زنجر")), "w_cash");
            if (rnd() < 0.5) Put(d, "cat_coffee", Amt(0.75, 2), Pick(L("Coffee", "قهوة"), L("Karak tea", "شاي كرك"), L("Nescafe on the way", "نسكافيه عالطريق")), "demo_w_cliq");
            if (dow <= 4 && rnd() < 0.6) Put(d, "cat_transport", Amt(1, 3), Pick(L("Taxi", "تكسي"), L("Bus", "باص"), L("Ride to work", "توصيلة للدوام")), "w_cash");
            if (dom == 6) Put(d, "cat_bills", R(8), L("Mobile top-up", "شحن رصيد الموبايل"), "w_cash", OMAR);
            if (dom == 15) Put(d, "cat_bills", Amt(18, 28), L("Electricity bill", "فاتورة الكهرباء"), "w_bank", SARA);
            if (dom == 12) Put(d, "cat_subs", R(6), L("Streaming subscription", "اشتراك منصة أفلام"), "w_bank", SARA);
            if (dow == 5 && rnd() < 0.4) Put(d, "cat_family", Amt(5, 12), Pick(L("Knafeh for family visit", "كنافة لزيارة الأهل"), L("Sweets for parents", "حلويات للأهل")), "w_cash");
            if (dow == 4 && rnd() < 0.4) Put(d, "cat_entertainment", Amt(4, 9), Pick(L("Coffee with friends", "قعدة مع الأصحاب"), L("Cinema", "سينما")), "w_cash");
            if (rnd() < 0.05) Put(d, "cat_shopping", Amt(8, 25), Pick(L("Clothes", "ملابس"), L("Household items", "أغراض للبيت")), "w_bank");
            if (rnd() < 0.04) Put(d, "cat_health", Amt(3, 10), L("Pharmacy", "صيدلية"), "w_cash");
        }

        if (FindAny(state.Debts, "demo_debt_ahmad") is null)
            AddRecord(state, state.Debts, new Debt { Id = "demo_debt_ahmad", Person = L("Ahmad", "أحمد"), Phone = "0790000000", Direction = DebtDirection.Lent,
                Amount = R(50), Date = t0.AddDays(-40), DueDate = t0.AddDays(-10), Note = L("Lent for car repair", "دين لتصليح السيارة"), WalletId = "w_cash" });
        if (FindAny(state.Debts, "demo_debt_khaled") is null)
            AddRecord(state, state.Debts, new Debt { Id = "demo_debt_khaled", Person = L("Khaled", "خالد"), Phone = "", Direction = DebtDirection.Borrowed,
                Amount = R(20), Date = t0.AddDays(-12), DueDate = t0.AddDays(10), Note = L("Paid for my lunch", "دفع عني الغدا"), WalletId = "w_cash" });

        if (FindAny(state.Assets, "demo_asset_gold") is null)
            AddRecord(state, state.Assets, new Asset { Id = "demo_asset_gold", Kind = AssetKind.Gold, Name = L("Wedding gold", "ذهب العرس"),
                Grams = 30, Karat = 21, Date = t0.AddMonths(-30), Note = "" });
        if (FindAny(state.Assets, "demo_asset_flat") is null)
            AddRecord(state, state.Assets, new Asset { Id = "demo_asset_flat", Kind = AssetKind.Property, Name = L("Apartment", "الشقة"),
                Value = R(60000), PurchaseValue = R(52000), Date = t0.AddMonths(-60), Note = L("Family apartment (estimate)", "شقة العائلة (تقدير)") });

        var after = Counts();
        var res = new Dictionary<string, int>();
        for (var i = 0; i < CollectionKeys.Length; i++) res[CollectionKeys[i]] = after[i] - before[i];
        return res;
    }
}

using System.Text.Json;
using System.Text.Json.Nodes;
using Wafra.Core;

namespace Wafra.Core.Tests;

/// <summary>Regression tests for ChatGPT review #11 (docs/CODE-REVIEW.md, W56 reverse direction): new exports must be refused by
/// older readers, which would otherwise merge them with their own (different) content tie-break.</summary>
public sealed class Review11Tests : TestBase
{
    /// <summary>
    /// TEST-ONLY verbatim copy of the envelope validation of the OLD reader, WafraService.ReadPayload at commit f7a8885
    /// (src/Wafra.Core/Services/WafraService.Data.cs lines 116-127; identical at 477a8cf and 803b55a, where StateVersion = 2).
    /// Only the throw was turned into "return false" and StateVersion into the constant those builds had. Do not "fix" it:
    /// it documents what already-built readers do.
    /// </summary>
    private static bool OldReaderF7a8885AcceptsEnvelope(string json)
    {
        const int StateVersion = 2; // f7a8885 WafraService.cs:15
        JsonDocument doc;
        try { doc = JsonDocument.Parse((json ?? "").TrimStart('﻿')); }
        catch (JsonException) { return false; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("app", out var app) || app.ValueKind != JsonValueKind.String || app.GetString() != "wafra"
                || !root.TryGetProperty("version", out var ver) || ver.ValueKind != JsonValueKind.Number
                || !ver.TryGetDouble(out var v) || v < 1 || v > StateVersion
                || !root.TryGetProperty("state", out var st) || st.ValueKind != JsonValueKind.Object)
                return false; // f7a8885: throw Fail(ErrorCodes.Backup, "envelope");
            return true;
        }
    }

    /// <summary>The JS prototype's reader at f7a8885 / 477a8cf (app/core.js:1191, STATE_VERSION = 2 at :66), same rule:
    /// <c>data.app !== 'wafra' || !isNum(data.version) || data.version &lt; 1 || data.version &gt; STATE_VERSION</c> → err_backup.</summary>
    private static bool OldJsReaderAcceptsEnvelope(string json)
    {
        var data = JsonNode.Parse(json) as JsonObject;
        return data?["app"]?.GetValueKind() == JsonValueKind.String && (string)data["app"]! == "wafra"
            && data["version"]?.GetValueKind() == JsonValueKind.Number && (double)data["version"]! is >= 1 and <= 2
            && data["state"] is JsonObject;
    }

    [Fact]
    public void W56_OldReadersRejectEveryNewExport()
    {
        var s = Fresh();
        Core.AddTx(s, new TxInput { Type = TxType.Expense, CatId = "cat_food", Amount = 3, Date = D("2026-12-09"), WalletId = "w_cash" });
        foreach (var export in new[] { Core.ExportJson(s), Core.ExportJson(s, includeDeleted: false) })
        {
            Assert.Equal(WafraService.EnvelopeVersion, JsonNode.Parse(export)!["version"]!.GetValue<int>());
            Assert.False(OldReaderF7a8885AcceptsEnvelope(export));  // f7a8885 / 477a8cf / 803b55a: err_backup, nothing merged
            Assert.False(OldJsReaderAcceptsEnvelope(export));

            // sanity: the same file with the old envelope version WOULD have been accepted and merged by the old reader
            var asOld = JsonNode.Parse(export)!.AsObject(); asOld["version"] = 2;
            Assert.True(OldReaderF7a8885AcceptsEnvelope(asOld.ToJsonString()));
        }
        Assert.True(WafraService.EnvelopeVersion > 2);
    }

    [Fact]
    public void W56_NewReaderRestoresEveryEnvelopeVersion_HouseholdStillRequiresTheHashSchema()
    {
        var src = Fresh("en");
        Core.AddTx(src, new TxInput { Type = TxType.Expense, CatId = "cat_food", Amount = 7, Date = D("2026-12-09"), WalletId = "w_cash" });
        var current = Core.ExportJson(src);
        string Envelope(int version, int? hashSchema)
        {
            var n = JsonNode.Parse(current)!.AsObject();
            n["version"] = version;
            if (hashSchema is int h) n["hashSchema"] = h; else n.Remove("hashSchema");
            return n.ToJsonString();
        }
        // restore (backups made by earlier builds and by the JS prototype): envelopes 1, 2 and 3, with or without hashSchema
        foreach (var file in new[] { Envelope(1, null), Envelope(2, null), Envelope(2, 1), Envelope(3, 2), current })
        {
            var dst = Fresh("en");
            Core.ImportJson(dst, file);
            Assert.Equal(WafraService.WalletBalance(src, "w_cash"), WafraService.WalletBalance(dst, "w_cash"));
        }
        // a future envelope is refused as before
        Assert.Equal(ErrorCodes.Backup, Assert.Throws<DomainException>(() => Core.ImportJson(Fresh("en"), Envelope(4, 2))).Code);

        // household: only our hash schema, in any accepted envelope
        var merged = Fresh("en");
        Assert.True(Core.MergeHousehold(merged, current).Added > 0);
        Assert.Equal(WafraService.WalletBalance(src, "w_cash"), WafraService.WalletBalance(merged, "w_cash"));
        foreach (var file in new[] { Envelope(2, null), Envelope(2, 1), Envelope(3, 1), Envelope(3, null) })
            Assert.Equal(ErrorCodes.MergeVersion, Assert.Throws<DomainException>(() => Core.MergeHousehold(Fresh("en"), file)).Code);
    }
}

using Wafra.Core;
namespace Wafra.UI.Services;

/// <summary>
/// Deep links from notifications / app shortcuts / URLs: <c>wafra://add</c>, <c>wafra://add?type=income</c>,
/// <c>wafra://recurring/&lt;id&gt;</c>, <c>wafra://debts/&lt;id&gt;</c>, <c>wafra://loans/&lt;id&gt;</c>, <c>wafra://budgets</c>,
/// <c>wafra://goals[/&lt;id&gt;]</c>, <c>wafra://wallets</c>, <c>wafra://tx</c>, <c>wafra://home</c>,
/// <c>wafra://settings/notifications</c>, <c>wafra://setup</c>, <c>wafra://tour</c>. Unknown links open Home.
/// A link that arrives before the app is ready (cold start from a notification) is kept and handled once it is.
/// </summary>
public sealed partial class AppState
{
    private string? _pendingDeepLink;

    /// <summary>Raised to navigate (base-relative route, e.g. "more/recurring?focus=r1"). MainLayout handles it.</summary>
    public event Action<string>? NavigateRequested;

    /// <summary>Maps a deep link to a route (null = open the keypad). Pure, for tests.</summary>
    public static (string? Route, string? AddType) ResolveDeepLink(string link)
    {
        var l = (link ?? "").Trim();
        if (l.StartsWith("wafra://", StringComparison.OrdinalIgnoreCase)) l = l["wafra://".Length..];
        else if (l.StartsWith("wafra:", StringComparison.OrdinalIgnoreCase)) l = l["wafra:".Length..];
        l = l.Trim('/');
        var query = "";
        var q = l.IndexOf('?');
        if (q >= 0) { query = l[(q + 1)..]; l = l[..q]; }
        var parts = l.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var head = parts.Length > 0 ? parts[0].ToLowerInvariant() : "";
        var id = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : null;
        string Focus(string route) => id is null ? route : route + "?focus=" + Uri.EscapeDataString(id);

        return head switch
        {
            "add" => (null, QueryValue(query, "type") ?? "expense"),
            "recurring" or "bills" => (Focus("more/recurring"), null),
            "debts" or "debt" or "loans" or "loan" or "wallets" or "wallet" => (Focus("wallets"), null),
            "budgets" or "budget" => ("more/budgets", null),
            // wafra://income/<id>[?occurrence=yyyy-MM-dd] (or ?date=): the occurrence to confirm (W32)
            "income" or "incomes" => (Focus("more/income") + (id is not null && (QueryValue(query, "occurrence") ?? QueryValue(query, "date")) is { Length: 10 } od
                ? "&date=" + Uri.EscapeDataString(od) : ""), null),
            "goals" or "goal" when id == "new" => ("goals?new=1", null),
            "goals" or "goal" => (Focus("goals"), null),
            "tx" or "transactions" => ("tx", null),
            "settings" when id?.ToLowerInvariant() == "notifications" => ("more/notifications", null),
            "settings" when id?.ToLowerInvariant() is "household" or "help" or "budgets" or "recurring" or "pro" or "sms" or "income" => ("more/" + id!.ToLowerInvariant(), null),
            "notifications" => ("more/notifications", null),
            "settings" => ("more/settings", null),
            "household" => ("more/household", null),
            "captures" or "inbox" or "review" => ("captures", null),
            "sms-help" or "sms-ios" => ("more/sms-ios", null),
            "help" => ("more/help", null),
            "tour" => ("more/help?tour=1", null),
            "setup" => ("?setup=" + Uri.EscapeDataString(id ?? "all"), null),
            _ => ("", null),
        };
    }

    private static (string Head, string? Id, string Query) SplitLink(string link)
    {
        var l = (link ?? "").Trim();
        if (l.StartsWith("wafra://", StringComparison.OrdinalIgnoreCase)) l = l["wafra://".Length..];
        else if (l.StartsWith("wafra:", StringComparison.OrdinalIgnoreCase)) l = l["wafra:".Length..];
        l = l.Trim('/');
        var query = "";
        var q = l.IndexOf('?');
        if (q >= 0) { query = l[(q + 1)..]; l = l[..q]; }
        var parts = l.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return (parts.Length > 0 ? parts[0].ToLowerInvariant() : "", parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : null, query);
    }

    /// <summary>Query decoding as used for wafra:// links (exposed for tests).</summary>
    public static string? QueryValueForTests(string query, string key) => QueryValue(query, key);

    private static string? QueryValue(string query, string key)
    {
        foreach (var kv in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = kv.IndexOf('=');
            var k = i < 0 ? kv : kv[..i];
            // '+' = space (form encoding; iOS Shortcuts may send it) BEFORE percent-decoding, so an encoded "%2B" stays '+'
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return i < 0 ? "" : Uri.UnescapeDataString(kv[(i + 1)..].Replace('+', ' '));
        }
        return null;
    }

    /// <summary>Opens the screen for a deep link (from a notification tap, shortcut or URL).</summary>
    public Task HandleDeepLinkAsync(string link)
    {
        if (string.IsNullOrWhiteSpace(link)) return Task.CompletedTask;
        if (!Ready || RecoveryError is not null || !State.Settings.Onboarded)
        {
            _pendingDeepLink = link; // cold start / setup still running: handled by FlushDeepLinkAsync
            return Task.CompletedTask;
        }
        // bank SMS links (need state, not just a route)
        var (head, id, query) = SplitLink(link);
        switch (head)
        {
            case "capture" when id is not null:
                OpenCaptureLink(id);
                return Task.CompletedTask;
            case "undo-capture" when id is not null:
                // W24: a link can come from anywhere (another app, a web page): confirm first. Only the in-app toast's Undo
                // and a host-verified notification action (UndoCaptureFromNotificationAsync) undo directly.
                OpenUndoCaptureConfirm(id);
                return Task.CompletedTask;
            case "join":
                // Household invite (wafra://join?k=…): never joins by itself; HouseholdPanel shows what joining means and asks.
                PendingInvite = link;
                _ = _ui.CloseTopSheetAsync();
                NavigateRequested?.Invoke("more/household");
                return Task.CompletedTask;
            case "sms":
                var text = QueryValue(query, "text") ?? QueryValue(query, "body");
                if (string.IsNullOrWhiteSpace(text)) { ShowError("sms_unreadable"); return Task.CompletedTask; }
                return IngestSharedSmsAsync(QueryValue(query, "sender"), text, CaptureOrigin.Link);
        }
        var (route, addType) = ResolveDeepLink(link);
        if (route is null)
        {
            _ = _ui.CloseTopSheetAsync();
            _ui.OpenKeypad(null, addType);
            return Task.CompletedTask;
        }
        _ = _ui.CloseTopSheetAsync();
        NavigateRequested?.Invoke(route);
        return Task.CompletedTask;
    }

    /// <summary>Handles a link that arrived before the app was ready (called by MainLayout once the main UI shows).</summary>
    public Task FlushDeepLinkAsync()
    {
        var l = _pendingDeepLink;
        if (l is null || !Ready || RecoveryError is not null || !State.Settings.Onboarded) return Task.CompletedTask;
        _pendingDeepLink = null;
        return HandleDeepLinkAsync(l);
    }

    /// <summary>True when a cold-start deep link is waiting (MainLayout then skips "open on keypad").</summary>
    public bool HasPendingDeepLink => _pendingDeepLink is not null;
}

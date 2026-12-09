using System.Text.RegularExpressions;

namespace Wafra.UI.Services;

/// <summary>
/// W65: the ONLY deep links the web ledger accepts from outside (a tapped reminder, via the service worker). The web
/// launch path never reaches the general deep-link handler with anything else: no <c>wafra://sms</c> (message text), no
/// capture/undo links, no amounts or free text. A link is rebuilt from validated parts (screen + record id + the two
/// known parameters), never passed through. On a cold start the link travels in the URL FRAGMENT (<c>#link=…</c>),
/// which browsers never send to the host; a <c>?link=</c> query is ignored.
/// </summary>
public static partial class WebLaunchLink
{
    private static readonly HashSet<string> Screens = new(StringComparer.Ordinal)
    {
        "home", "add", "recurring", "debts", "loans", "budget", "budgets", "goals", "income", "wallets", "tx", "settings",
        "notifications", "help",
    };

    private static readonly HashSet<string> SettingsPages = new(StringComparer.Ordinal) { "notifications", "household" };

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex IdRe();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex DateRe();

    /// <summary>The safe, rebuilt link, or null when the link is not allowed on the web launch path.</summary>
    public static string? Sanitize(string? link)
    {
        if (string.IsNullOrWhiteSpace(link) || link.Length > 300) return null;
        var l = link.Trim();
        if (l.StartsWith("wafra://", StringComparison.OrdinalIgnoreCase)) l = l["wafra://".Length..];
        else return null;
        var query = "";
        var q = l.IndexOf('?');
        if (q >= 0) { query = l[(q + 1)..]; l = l[..q]; }
        var parts = l.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > 2) return null;
        var head = parts[0].ToLowerInvariant();
        if (!Screens.Contains(head)) return null;
        string? id = null;
        if (parts.Length == 2)
        {
            id = parts[1];
            if (!IdRe().IsMatch(id)) return null;
            if (head == "settings" && !SettingsPages.Contains(id.ToLowerInvariant())) return null;
            if (head is "home" or "add" or "tx" or "notifications" or "help") return null;
        }
        var args = query.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(kv => kv.Split('=', 2)).ToList();
        string suffix = "";
        foreach (var kv in args)
        {
            var key = kv[0].ToLowerInvariant();
            var val = kv.Length > 1 ? kv[1] : "";
            if (head == "add" && key == "type" && val is "expense" or "income") suffix = "?type=" + val;
            else if (head == "income" && id is not null && key == "occurrence" && DateRe().IsMatch(val)) suffix = "?occurrence=" + val;
            else return null; // any other parameter (text, amount, sender…) is refused outright
        }
        return "wafra://" + head + (id is null ? "" : "/" + id) + suffix;
    }

    /// <summary>The cold-start link from a URL: only from the fragment <c>#link=…</c>, never from the query.</summary>
    public static string? FromUrl(string? absoluteUrl)
    {
        if (string.IsNullOrEmpty(absoluteUrl)) return null;
        var hash = absoluteUrl.IndexOf('#');
        if (hash < 0) return null;
        foreach (var kv in absoluteUrl[(hash + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = kv.IndexOf('=');
            if (i > 0 && kv[..i] == "link")
            {
                try { return Sanitize(Uri.UnescapeDataString(kv[(i + 1)..])); }
                catch (UriFormatException) { return null; }
            }
        }
        return null;
    }
}

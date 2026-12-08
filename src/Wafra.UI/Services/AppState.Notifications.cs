using Microsoft.Extensions.Logging;
using Wafra.Core;

namespace Wafra.UI.Services;

/// <summary>v4 on-device reminders: after every successful save and on resume, the Core NotificationPlan is rendered in the
/// current language and handed to the host's <see cref="INotificationService"/> (debounced ~1 s; errors swallowed + logged).</summary>
public sealed partial class AppState
{
    private readonly INotificationService _notifications;
    private readonly ILogger<AppState>? _logger;
    private CancellationTokenSource? _notifCts;

    /// <summary>Debounce window for rescheduling (tests may shorten it).</summary>
    public TimeSpan NotificationDebounce { get; set; } = TimeSpan.FromSeconds(1);

    public INotificationService Notifications => _notifications;

    /// <summary>Completes when the last scheduled reschedule ran (tests).</summary>
    public Task LastNotificationTask { get; private set; } = Task.CompletedTask;

    private void ScheduleNotifications()
    {
        if (!Ready || RecoveryError is not null || !State.Settings.Onboarded) return;
        _notifCts?.Cancel();
        var cts = _notifCts = new CancellationTokenSource();
        LastNotificationTask = RescheduleSoonAsync(cts.Token);
    }

    private async Task RescheduleSoonAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(NotificationDebounce, ct);
            await RescheduleNotificationsAsync();
        }
        catch (OperationCanceledException) { /* superseded by a newer save */ }
    }

    /// <summary>Builds the plan (empty when the master toggle is off) and hands it to the host now. Never throws.</summary>
    public async Task RescheduleNotificationsAsync()
    {
        try
        {
            var now = Core.Clock.Now.ToLocalTime();
            var plan = Core.NotificationPlan(State, now); // Core returns an empty plan when Notifications.Enabled is false
            await _notifications.RescheduleAsync(plan, RenderNotification, Lang);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Rescheduling notifications failed");
        }
    }

    /// <summary>Notification text in the current language (TitleKey/BodyKey + Params).</summary>
    public (string Title, string Body) RenderNotification(NotificationItem item)
    {
        var vars = FormatParams(item.Params);
        if (item.Kind == "entry" && vars.TryGetValue("label", out var lbl) && lbl is string l && l.Length > 0)
            return (_loc.T(item.TitleKey, vars) + " · " + l, _loc.T(item.BodyKey, vars));
        return (_loc.T(item.TitleKey, vars), _loc.T(item.BodyKey, vars));
    }

    /// <summary>Formats Core params for display: money, dates, |days|, percentages, localized reason codes, joined names.</summary>
    internal Dictionary<string, object?> FormatParams(IReadOnlyDictionary<string, object?> ps)
    {
        var vars = new Dictionary<string, object?>(StringComparer.Ordinal);
        var cur = ps.TryGetValue("currency", out var cv) ? cv as string : null;
        var counts = ps.TryGetValue("counts", out var cnt) && cnt is IEnumerable<int> ci ? ci.ToList() : null;
        foreach (var (k, v) in ps)
        {
            vars[k] = v switch
            {
                decimal d when k is "amount" && cur is not null => _loc.MoneyIn(d, cur),
                null when k == "merchant" => "",
                decimal d when k is "pct" or "percent" => (int)Math.Round(d),
                string code when k == "reason" => _loc.Has(code) ? _loc[code] : _loc["err_generic"],
                string lk when k == "label" && lk.StartsWith("entry_preset_", StringComparison.Ordinal) => _loc[lk],
                decimal d => _loc.Money(d),
                int i when k == "days" => Math.Abs(i),
                DateOnly dt => _loc.DateShort(dt),
                IEnumerable<string> names when k == "names" && counts is not null =>
                    _loc.JoinList(names.Select((nm, i) => i < counts.Count && counts[i] > 1 && !nm.Contains('×') ? $"{nm} ×{counts[i]}" : nm)),
                IEnumerable<string> names => _loc.JoinList(names),
                _ => v,
            };
        }
        return vars;
    }

    /// <summary>Settings → Notifications "Send test notification".</summary>
    public async Task SendTestNotificationAsync()
    {
        try
        {
            if (!await _notifications.IsPermittedAsync() && !await _notifications.RequestPermissionAsync())
            {
                ShowError("notif_permission_off");
                return;
            }
            await _notifications.SendTestAsync(_loc["notif_test_title"], _loc["notif_test_body"]);
            _toast.Show(_loc["notif_test_sent"]);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Test notification failed");
            ShowError("err_generic");
        }
    }

    /// <summary>Asks the OS for permission (never on first launch: wizard step 8 / settings only). Marks the checklist item.</summary>
    public async Task<bool> RequestNotificationPermissionAsync()
    {
        bool ok;
        try { ok = await _notifications.RequestPermissionAsync(); }
        catch (Exception ex) { _logger?.LogWarning(ex, "Notification permission request failed"); ok = false; }
        if (ok)
        {
            await ActAsync(s =>
            {
                s.Settings.Notifications ??= WafraService.DefaultNotifications();
                s.Settings.Notifications.Enabled = true;
                WafraService.MarkSetupStep(s, SetupSteps.Notifications);
            });
        }
        return ok;
    }
}

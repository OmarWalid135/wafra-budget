using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.JSInterop;
using Wafra.UI.Services;

namespace Wafra.Web.Services;

/// <summary>"Ads" section of wwwroot/appsettings.json. Empty in the repo: no banner, no AdSense script.</summary>
public sealed record WebAdOptions(string PublisherId, string SlotId, bool DemoPlaceholder)
{
    private static readonly Regex Pub = new(@"^ca-pub-\d{10,20}$", RegexOptions.CultureInvariant);
    private static readonly Regex Slot = new(@"^\d{5,20}$", RegexOptions.CultureInvariant);

    /// <summary>A real AdSense unit is configured (publisher id ca-pub-… AND a numeric slot id).</summary>
    public bool AdSenseConfigured => Pub.IsMatch(PublisherId) && Slot.IsMatch(SlotId);

    public static WebAdOptions From(IConfiguration config)
    {
        var s = config.GetSection("Ads");
        return new((s["PublisherId"] ?? "").Trim(), (s["SlotId"] ?? "").Trim(),
            string.Equals(s["DemoPlaceholder"], "true", StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// Web banner via Google AdSense. The script (pagead2.googlesyndication.com) is injected ONLY when a publisher id and a slot
/// id are configured; otherwise nothing is loaded. With Ads:DemoPlaceholder=true (local demo only) an outlined "Ad" box is
/// drawn instead and no script is loaded. AdSense only receives the empty slot element and the site's base URL (no route,
/// no query): never page content or financial data. Unfilled / blocked → <see cref="Filled"/> = false → the slot collapses.
/// </summary>
public sealed class WebAdHost(IJSRuntime js, WebAdOptions options) : IAdHost, IAsyncDisposable
{
    private IJSObjectReference? _module;
    private DotNetObjectReference<WebAdHost>? _ref;
    private bool _filled = true; // reserve the space while the request is pending; collapse on "unfilled" / error

    public bool ShowsWebBanner => options.AdSenseConfigured || options.DemoPlaceholder;
    public bool Filled => _filled;
    public event Action? FillChanged;

    public async Task RenderAsync(ElementReference slot)
    {
        if (!ShowsWebBanner) return;
        try
        {
            _module ??= await js.InvokeAsync<IJSObjectReference>("import", "./js/wafra-ads.js");
            _ref ??= DotNetObjectReference.Create(this);
            if (options.AdSenseConfigured)
                await _module.InvokeVoidAsync("renderAdSense", slot, options.PublisherId, options.SlotId, _ref);
            else
                await _module.InvokeVoidAsync("renderPlaceholder", slot);
        }
        catch (Exception)
        {
            SetFilled(false); // script blocked / JS failure: never break the app, just collapse
        }
    }

    [JSInvokable]
    public void OnAdStatus(bool filled) => SetFilled(filled);

    private void SetFilled(bool filled)
    {
        if (_filled == filled) return;
        _filled = filled;
        FillChanged?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        _ref?.Dispose();
        if (_module is not null)
        {
            try { await _module.DisposeAsync(); } catch (JSDisconnectedException) { }
        }
    }
}

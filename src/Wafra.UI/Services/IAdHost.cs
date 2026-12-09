using Microsoft.AspNetCore.Components;

namespace Wafra.UI.Services;

/// <summary>
/// Web banner ad host. <see cref="ShowsWebBanner"/> = a banner slot is reserved at the bottom of the app (below the tab bar);
/// <see cref="RenderAsync"/> fills that slot (e.g. AdSense). Implementations must never receive page content or financial
/// data: they only get the empty slot element. Native apps show their banner OUTSIDE the WebView and use <see cref="NoAdHost"/>.
/// </summary>
public interface IAdHost
{
    bool ShowsWebBanner { get; }
    /// <summary>Fills the slot. Returns when the request was made; <see cref="Filled"/> tells whether an ad is shown.</summary>
    Task RenderAsync(ElementReference slot);
    /// <summary>True once an ad filled the slot (false → the slot collapses to 0 height). Hosts that can't tell keep it true.</summary>
    bool Filled => true;
    /// <summary>Raised when <see cref="Filled"/> changes.</summary>
    event Action? FillChanged { add { } remove { } }
}

/// <summary>Default: no web banner.</summary>
public sealed class NoAdHost : IAdHost
{
    public bool ShowsWebBanner => false;
    public Task RenderAsync(ElementReference slot) => Task.CompletedTask;
}

/// <summary>
/// Local demo only (web: appsettings "DemoAdPlaceholder": true): reserves the banner row and shows a dashed "Ad" outline.
/// No script, no network request. W46: no third-party ad script ever runs on the ledger origin.
/// </summary>
public sealed class DemoAdHost : IAdHost
{
    public bool ShowsWebBanner => true;
    /// <summary>The banner draws the placeholder itself (AdBanner checks for this type); nothing to load.</summary>
    public Task RenderAsync(ElementReference slot) => Task.CompletedTask;
}

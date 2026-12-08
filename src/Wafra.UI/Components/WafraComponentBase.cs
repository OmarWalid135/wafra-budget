using Microsoft.AspNetCore.Components;

namespace Wafra.UI.Components;

/// <summary>
/// Base class of every Wafra.UI component (via _Imports.razor). It subscribes to the "language|currency" cascading
/// value provided by MainLayout, so a language or currency switch re-renders EVERY component, including children
/// whose own parameters did not change (Blazor would otherwise skip them and keep text formatted in the old
/// language, e.g. an Arabic month title or "د.أ" amounts in English mode). The key also carries a revision that MainLayout
/// bumps on every AppState / UiState change, so every screen reflects the latest data.
/// </summary>
public abstract class WafraComponentBase : ComponentBase
{
    public const string LocKeyName = "WafraLocKey";

    [CascadingParameter(Name = LocKeyName)] public string? LocKey { get; set; }
}

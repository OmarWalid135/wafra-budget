using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wafra.Core;
using Wafra.UI.Services;

namespace Wafra.UI;

public static class WafraUIServiceCollectionExtensions
{
    /// <summary>
    /// Registers the shared UI services: WafraService (system clock, unless the host registered one), Loc, ToastService,
    /// UiState, AppState. The host must ALSO register its own <see cref="IWafraStore"/> and <see cref="IPlatformServices"/>.
    /// Scoped = one instance per app in Blazor WASM, one per BlazorWebView in MAUI.
    /// Pro (W09/W12): register an <see cref="IEntitlementVerifier"/> (picked up by WafraService) and ONE
    /// <see cref="IEntitlementService"/>: <see cref="AddWafraWebEntitlements"/> (web, signed codes) or
    /// <see cref="AddWafraNativeBetaEntitlements"/> (store builds). Without one, the app runs as free tier with no Pro path.
    /// </summary>
    public static IServiceCollection AddWafraUI(this IServiceCollection services)
    {
        services.TryAddSingleton<IClock>(SystemClock.Instance);
        // Default verifier = accepts nothing (Pro codes stay locked). Hosts register their own (web: WebCrypto,
        // native: beta stub) before or after this call; a later AddSingleton wins.
        services.TryAddSingleton<IEntitlementVerifier, NoEntitlementVerifier>();
        // Scoped (one per app in WASM / per BlazorWebView in MAUI) so the Pro override can see the scoped entitlement.
        // proOverride: Pro without a code (native beta). Resolved lazily inside the lambda → no DI cycle; checks
        // CanRedeemCodes FIRST so the code-based service (whose IsPro asks Core) is never re-entered.
        services.TryAddScoped(sp => new WafraService(sp.GetRequiredService<IClock>(), sp.GetService<IEntitlementVerifier>(),
            () => sp.GetService<IEntitlementService>() is { } e && !e.CanRedeemCodes && e.IsPro));
        services.TryAddScoped<Loc>();
        services.TryAddScoped<ToastService>();
        services.TryAddScoped<UiState>();
        // v4: hosts register their own INotificationService (MAUI local notifications / web Notification API); default = no-op.
        services.TryAddScoped<INotificationService, NoOpNotificationService>();
        services.TryAddScoped<ISmsCaptureService, NoOpSmsCaptureService>();
        services.TryAddScoped<WafraJs>();
        services.TryAddScoped<AppState>();
        return services;
    }

    /// <summary>Web: Pro = signed unlock code verified by Core (code entry shown on the Pro screen).</summary>
    public static IServiceCollection AddWafraWebEntitlements(this IServiceCollection services)
    {
        services.TryAddScoped<IEntitlementService, CodeEntitlementService>();
        return services;
    }

    /// <summary>Native store beta: all features free, no purchase UI, no code entry, no external payment path.</summary>
    public static IServiceCollection AddWafraNativeBetaEntitlements(this IServiceCollection services)
    {
        services.TryAddScoped<IEntitlementService, NativeBetaEntitlementService>();
        return services;
    }
}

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
    /// Wafra is free (ad-supported): no Pro / entitlement services. Optional host services: <see cref="IAdHost"/> (web banner),
    /// <see cref="IAdsPrivacy"/> (native consent form), notifications, SMS capture.
    /// </summary>
    public static IServiceCollection AddWafraUI(this IServiceCollection services)
    {
        services.TryAddSingleton<IClock>(SystemClock.Instance);
        services.TryAddScoped(sp => new WafraService(sp.GetRequiredService<IClock>()));
        services.TryAddScoped<Loc>();
        services.TryAddScoped<ToastService>();
        services.TryAddScoped<UiState>();
        // v4: hosts register their own INotificationService (MAUI local notifications / web Notification API); default = no-op.
        services.TryAddScoped<INotificationService, NoOpNotificationService>();
        services.TryAddScoped<ISmsCaptureService, NoOpSmsCaptureService>();
        services.TryAddScoped<WafraJs>();
        // ads: web banner host (default none) and the native privacy-options entry point (MAUI registers its own)
        services.TryAddScoped<IAdHost, NoAdHost>();
        services.TryAddSingleton<IAdsPrivacy, NoOpAdsPrivacy>();
        // W67: what this build does, for the privacy wording (hosts register their own; default = the web ledger)
        services.TryAddSingleton(HostPrivacyProfile.Web);
        // W64: "Delete all data" purge of every Wafra-controlled copy (hosts register their own; default = none)
        services.TryAddScoped<IDeviceDataPurge, NoOpDeviceDataPurge>();
        services.TryAddScoped<AppState>();
        return services;
    }

    /// <summary>Obsolete: Wafra has no Pro tier any more. Kept as a no-op so hosts keep compiling until they drop the call.</summary>
    [Obsolete("Wafra is free; remove this call.")]
    public static IServiceCollection AddWafraWebEntitlements(this IServiceCollection services) => services;

    /// <summary>Obsolete: Wafra has no Pro tier any more. Kept as a no-op so hosts keep compiling until they drop the call.</summary>
    [Obsolete("Wafra is free; remove this call.")]
    public static IServiceCollection AddWafraNativeBetaEntitlements(this IServiceCollection services) => services;
}

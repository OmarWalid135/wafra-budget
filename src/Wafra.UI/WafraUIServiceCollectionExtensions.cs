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
    /// </summary>
    public static IServiceCollection AddWafraUI(this IServiceCollection services)
    {
        services.TryAddSingleton<IClock>(SystemClock.Instance);
        services.TryAddSingleton(sp => new WafraService(sp.GetRequiredService<IClock>()));
        services.TryAddScoped<Loc>();
        services.TryAddScoped<ToastService>();
        services.TryAddScoped<UiState>();
        services.TryAddScoped<AppState>();
        return services;
    }
}

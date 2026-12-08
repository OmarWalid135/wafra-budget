using Microsoft.Extensions.DependencyInjection;
using Wafra.Core;

namespace Wafra.UI.Services;

/// <summary>
/// Who decides whether Pro features are unlocked (W09). The UI never decides by itself:
/// <list type="bullet">
/// <item>Web: <see cref="CodeEntitlementService"/>: Pro = a signed code verified by Core; the Pro screen shows code entry.</item>
/// <item>Native store builds (beta): <see cref="NativeBetaEntitlementService"/>: everything is free, no purchase UI,
/// and NO external payment / code path (store rules).</item>
/// </list>
/// Hosts register exactly one implementation (scoped) before or after <c>AddWafraUI()</c>.
/// </summary>
public interface IEntitlementService
{
    /// <summary>Pro features unlocked.</summary>
    bool IsPro { get; }

    /// <summary>The Pro screen may show "enter your unlock code" (web only; never on native store builds).</summary>
    bool CanRedeemCodes { get; }

    /// <summary>Starts an in-app purchase (native, future). Returns true when Pro is now unlocked.</summary>
    Task<bool> PurchaseAsync();

    /// <summary>Restores earlier purchases / re-checks the stored entitlement.</summary>
    Task RestoreAsync();
}

/// <summary>Web: Pro comes from a signed code that Core verified (<see cref="WafraService.HasPro"/>).</summary>
public sealed class CodeEntitlementService(IServiceProvider services) : IEntitlementService
{
    // AppState depends on IEntitlementService, so resolve it lazily (same scope) to avoid a constructor cycle.
    private AppState App => services.GetRequiredService<AppState>();

    public bool IsPro => App.Core.HasPro(App.State);
    public bool CanRedeemCodes => true;
    public Task<bool> PurchaseAsync() => Task.FromResult(false); // codes only on the web
    public Task RestoreAsync() => App.VerifyProAsync();
}

/// <summary>Native store beta: all features free, no purchase UI, no code entry, no external payment mention.</summary>
public sealed class NativeBetaEntitlementService : IEntitlementService
{
    public bool IsPro => true;
    public bool CanRedeemCodes => false;
    public Task<bool> PurchaseAsync() => Task.FromResult(true);
    public Task RestoreAsync() => Task.CompletedTask;
}

/// <summary>Fallback when the host registered nothing: free tier, no codes, no purchases (store-safe).</summary>
public sealed class FreeTierEntitlementService : IEntitlementService
{
    public bool IsPro => false;
    public bool CanRedeemCodes => false;
    public Task<bool> PurchaseAsync() => Task.FromResult(false);
    public Task RestoreAsync() => Task.CompletedTask;
}

/// <summary>Default <see cref="IEntitlementVerifier"/> when the host registered none: verifies nothing.</summary>
public sealed class NoEntitlementVerifier : IEntitlementVerifier
{
    public Task<bool> VerifyAsync(byte[] payload, byte[] signature) => Task.FromResult(false);
}

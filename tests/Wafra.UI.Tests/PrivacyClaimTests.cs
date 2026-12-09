using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Wafra.Core;
using Wafra.UI;
using Wafra.UI.Services;
using Xunit;

namespace Wafra.UI.Tests;

/// <summary>
/// "Your money data stays on this device" must stay TRUE. These proof tests fail the build if a network path is added
/// to the shared code or a third-party origin to the web ledger / JS prototype (network audit: docs/PRIVACY.md).
/// </summary>
public class PrivacyClaimTests
{
    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Wafra.slnx"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    private static IEnumerable<string> Files(string dir, params string[] exts) =>
        Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)
                        && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .Where(f => exts.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase)));

    // ---- (1) Wafra.Core and Wafra.UI reference no network API --------------------------------------------------

    private static readonly string[] NetworkNamespaces =
        ["System.Net.Http", "System.Net.WebSockets", "System.Net.Sockets", "System.Net.Mail", "System.Net.NetworkInformation", "System.Net.Quic", "System.Net.Security"];

    private static readonly string[] NetworkTypes =
        ["System.Net.WebRequest", "System.Net.HttpWebRequest", "System.Net.WebClient", "System.Net.Dns", "System.Net.HttpListener", "System.Net.FtpWebRequest"];

    [Theory]
    [InlineData(typeof(WafraService))] // Wafra.Core
    [InlineData(typeof(Loc))]          // Wafra.UI
    public void SharedAssembliesReferenceNoNetworkApi(Type marker)
    {
        using var pe = new PEReader(File.OpenRead(marker.Assembly.Location));
        var md = pe.GetMetadataReader();
        var hits = new List<string>();
        foreach (var h in md.TypeReferences)
        {
            var t = md.GetTypeReference(h);
            var full = md.GetString(t.Namespace) + "." + md.GetString(t.Name);
            if (NetworkNamespaces.Any(ns => full.StartsWith(ns + ".", StringComparison.Ordinal)) || NetworkTypes.Contains(full))
                hits.Add(full);
        }
        foreach (var h in md.AssemblyReferences)
        {
            var name = md.GetString(md.GetAssemblyReference(h).Name);
            if (name.StartsWith("System.Net.", StringComparison.Ordinal) && name != "System.Net.Primitives") hits.Add("assembly " + name);
        }
        Assert.True(hits.Count == 0, marker.Assembly.GetName().Name + " references network APIs: " + string.Join(", ", hits.Distinct()));
    }

    [Fact]
    public void SharedSourcesAndJsUseNoNetworkApi()
    {
        var root = Root();
        var bad = new Regex(@"\bHttpClient\b|\bWebSocket\b|\bXMLHttpRequest\b|\bfetch\s*\(|sendBeacon|\bEventSource\b|importScripts|\bimport\s*\(\s*['""]https?:", RegexOptions.Compiled);
        var files = Files(Path.Combine(root, "src", "Wafra.Core"), ".cs")
            .Concat(Files(Path.Combine(root, "src", "Wafra.UI"), ".cs", ".razor", ".js"));
        var hits = files.SelectMany(f => File.ReadLines(f).Select((l, i) => (f, i, l)))
            .Where(x => !x.l.TrimStart().StartsWith("//") && !x.l.TrimStart().StartsWith("///") && bad.IsMatch(x.l))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}").ToList();
        Assert.True(hits.Count == 0, "network API in shared code: " + string.Join(", ", hits));
    }

    /// <summary>The only external URL in shared code is the WhatsApp link the USER taps (opened outside the app).</summary>
    [Fact]
    public void SharedCodeOnlyLinksToWhatsApp()
    {
        var root = Root();
        var url = new Regex(@"https?://([a-z0-9.-]+)", RegexOptions.IgnoreCase);
        var hosts = Files(Path.Combine(root, "src", "Wafra.Core"), ".cs")
            .Concat(Files(Path.Combine(root, "src", "Wafra.UI"), ".cs", ".razor", ".js", ".css", ".html", ".json"))
            .SelectMany(f => url.Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value.ToLowerInvariant()))
            .Where(h => h is not ("wa.me" or "www.w3.org"))
            .Distinct().ToList();
        Assert.True(hosts.Count == 0, "unexpected origins in shared code: " + string.Join(", ", hosts));
    }

    // ---- (2) Web: CSP and no third-party origins --------------------------------------------------------------

    [Fact]
    public void WebCspKeepsConnectSrcSelf()
    {
        var html = File.ReadAllText(Path.Combine(Root(), "src", "Wafra.Web", "wwwroot", "index.html"));
        var csp = Regex.Match(html, "http-equiv=\"Content-Security-Policy\" content=\"([^\"]+)\"");
        Assert.True(csp.Success, "CSP meta missing");
        var d = csp.Groups[1].Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("connect-src 'self'", d);
        Assert.Contains("default-src 'self'", d);
        Assert.Contains("frame-src 'none'", d);
        Assert.DoesNotContain(d, x => x.Contains("http", StringComparison.OrdinalIgnoreCase) || x.Contains('*'));
    }

    [Fact]
    public void WebStaticSourcesHaveNoThirdPartyOrigin()
    {
        var root = Root();
        var url = new Regex(@"(?:https?:)?//([a-z0-9-]+(?:\.[a-z0-9-]+)+)", RegexOptions.IgnoreCase);
        var hits = Files(Path.Combine(root, "src", "Wafra.Web", "wwwroot"), ".html", ".js", ".css", ".json", ".webmanifest", ".svg")
            .Concat(Files(Path.Combine(root, "src", "Wafra.UI", "wwwroot"), ".html", ".js", ".css", ".json", ".svg"))
            .SelectMany(f => url.Matches(File.ReadAllText(f)).Select(m => Path.GetFileName(f) + ": " + m.Groups[1].Value))
            .Where(h => !h.EndsWith(": www.w3.org", StringComparison.Ordinal)) // SVG XML namespace, never fetched
            .ToList();
        Assert.True(hits.Count == 0, "third-party origins in the web ledger: " + string.Join(", ", hits));
    }

    /// <summary>
    /// The PUBLISHED wwwroot (dotnet publish src/Wafra.Web). Runs when WAFRA_WEB_PUBLISH_DIR points to it (CI web job).
    /// Our own files may contain no origin but the SVG namespace; Microsoft's runtime files under _framework may only
    /// contain the documentation links they ship (text in comments / error messages, never loaded: CSP connect-src 'self').
    /// </summary>
    [Fact]
    public void PublishedWwwrootHasNoThirdPartyOrigin()
    {
        var dir = Environment.GetEnvironmentVariable("WAFRA_WEB_PUBLISH_DIR");
        if (string.IsNullOrEmpty(dir)) return; // only in CI after the publish (see .github/workflows/dotnet.yml, web job)
        Assert.True(Directory.Exists(dir), dir);
        string[] frameworkDocHosts =
        [
            "aka.ms", "github.com", "developer.mozilla.org", "www.w3.org", "www.ietf.org", "tools.ietf.org", "unicode.org",
            "pubs.opengroup.org", "en.wikipedia.org", "dotnet.generated.invalid", "site.com", "rumkin.com", "kripken.github.io",
        ];
        var url = new Regex(@"https?://([a-z0-9-]+(?:\.[a-z0-9-]+)+)", RegexOptions.IgnoreCase);
        var hits = new List<string>();
        foreach (var f in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                     .Where(f => Regex.IsMatch(f, @"\.(html|js|mjs|css|json|webmanifest|svg|txt)$", RegexOptions.IgnoreCase)))
        {
            var inFramework = f.Replace('\\', '/').Contains("/_framework/");
            foreach (Match m in url.Matches(File.ReadAllText(f)))
            {
                var host = m.Groups[1].Value.ToLowerInvariant();
                var ok = inFramework ? frameworkDocHosts.Contains(host) : host == "www.w3.org";
                if (!ok) hits.Add(Path.GetRelativePath(dir, f) + ": " + host);
            }
        }
        Assert.True(hits.Count == 0, "third-party origins in the published web ledger: " + string.Join(", ", hits.Distinct()));
    }

    // ---- (3) JS prototype (app/) --------------------------------------------------------------------------------

    [Fact]
    public void JsPrototypeMakesNoThirdPartyRequest()
    {
        var app = Path.Combine(Root(), "app");
        if (!Directory.Exists(app)) return;
        var files = Files(app, ".js", ".html", ".css", ".webmanifest").ToList();
        var bad = new Regex(@"\bXMLHttpRequest\b|\bWebSocket\b|sendBeacon|\bEventSource\b|importScripts", RegexOptions.Compiled);
        foreach (var f in files)
        {
            var t = File.ReadAllText(f);
            Assert.False(bad.IsMatch(t), Path.GetFileName(f) + " uses a network API");
            if (Regex.IsMatch(t, @"\bfetch\s*\("))
            {
                // only the offline service worker, and only for same-origin requests
                Assert.Equal("sw.js", Path.GetFileName(f));
                Assert.Contains("url.origin !== self.location.origin) return", t);
            }
            foreach (Match m in Regex.Matches(t, @"https?://([a-z0-9.-]+)", RegexOptions.IgnoreCase))
                Assert.True(m.Groups[1].Value is "wa.me" or "www.w3.org", Path.GetFileName(f) + " contains " + m.Value);
        }
    }

    // ---- (4) strings: EN + AR complete ----------------------------------------------------------------------------

    [Fact]
    public void PrivacyStringsExistInEnglishAndArabic()
    {
        var t = typeof(Loc).Assembly.GetType("Wafra.UI.Services.LocStringsPrivacy", throwOnError: true)!;
        var en = (IReadOnlyDictionary<string, string>)t.GetField("En", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var ar = (IReadOnlyDictionary<string, string>)t.GetField("Ar", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        Assert.Equal(en.Keys.OrderBy(k => k), ar.Keys.OrderBy(k => k));
        Assert.All(en, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), kv.Key));
        Assert.All(ar, kv => Assert.Matches(@"[؀-ۿ]", kv.Value)); // really Arabic
        var L = new Loc { Lang = "ar" };
        Assert.All(en.Keys, k => Assert.Equal(ar[k], L[k]));
        L.Lang = "en";
        Assert.All(en.Keys, k => Assert.Equal(en[k], L[k]));
    }
}

/// <summary>The trust message is visible: wizard first screen, Your privacy screen (app vs web wording), badge, Settings.</summary>
public class PrivacyScreenTests : TestContext
{
    private readonly FailingStore _store = new();

    private sealed class NativeAds : IAdsPrivacy
    {
        public bool IsSupported => true;
        public Task<bool> IsPrivacyOptionsRequiredAsync() => Task.FromResult(false);
        public Task ShowPrivacyOptionsAsync() => Task.CompletedTask;
    }

    private IRenderedComponent<Routes> Start(string lang, bool app, bool onboarded = true)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./_content/Wafra.UI/js/wafra.js");
        Services.AddSingleton<IWafraStore>(_store);
        Services.AddSingleton<IPlatformServices>(new FakePlatform());
        if (app) Services.AddSingleton<IAdsPrivacy>(new NativeAds());
        Services.AddWafraUI();
        if (onboarded)
        {
            var s = WafraService.DefaultState(lang);
            s.Settings.Onboarded = true;
            s.Settings.Lang = lang;
            _store.Initial = s;
        }
        return RenderComponent<Routes>();
    }

    [Theory]
    [InlineData("en", "Your money data is kept on this device")]
    [InlineData("ar", "بياناتك المالية محفوظة على هذا الجهاز")]
    public void WizardFirstScreenShowsTrustLineAndExpandsPrivacy(string lang, string text)
    {
        var cut = Start(lang, app: false, onboarded: false);
        cut.WaitForAssertion(() => Assert.Contains("setup-wizard", cut.Markup));
        if (lang == "en") cut.InvokeAsync(() => Services.GetRequiredService<AppState>().SetLangAsync("en"));
        cut.WaitForAssertion(() => Assert.Contains(text, cut.Find(".privacy-trust-line").TextContent));
        Assert.Single(cut.FindAll(".privacy-trust-line svg"));          // lock icon
        cut.Find(".privacy-trust-more").Click();
        cut.WaitForAssertion(() => Assert.Contains("privacy-panel", cut.Markup));
    }

    [Theory]
    [InlineData("en", true)]
    [InlineData("en", false)]
    [InlineData("ar", true)]
    [InlineData("ar", false)]
    public void PrivacyScreenIsTrueForTheHost(string lang, bool app)
    {
        var cut = Start(lang, app);
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        Services.GetRequiredService<NavigationManager>().NavigateTo("more/privacy");
        cut.WaitForAssertion(() => Assert.Contains("privacy-panel", cut.Markup));
        var L = Services.GetRequiredService<Loc>();
        var html = cut.Find(".privacy-panel").TextContent;
        Assert.Contains(L["pv_stays_2"], html);   // SMS: parsed on the phone, raw text never stored
        Assert.Contains(L["pv_you_2"], html);     // household share = a file you send
        Assert.Contains(L["pv_delete_2"], html);  // no account to delete
        if (app)
        {
            Assert.Contains(L["pv_ads_app_1"], html);
            Assert.Contains(L["pv_ads_app_2"], html);
            Assert.DoesNotContain(L["pv_ads_web"], html);
        }
        else
        {
            Assert.Contains(L["pv_ads_web"], html);
            Assert.DoesNotContain("AdMob", html);
            Assert.DoesNotContain("Firebase", html);
        }
        cut.Find(".pv-policy-btn").Click();
        cut.WaitForAssertion(() => Assert.Contains("pv-policy-text", cut.Markup));
        Assert.Contains(L[app ? "pv_policy_app" : "pv_policy_web"], cut.Find(".pv-policy-text").TextContent);
    }

    [Fact]
    public void BadgeOnWalletsAndRowInSettingsOpenThePrivacyScreen()
    {
        var cut = Start("en", app: true);
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("wallets");
        cut.WaitForAssertion(() => Assert.Contains("Stored on this device", cut.Find(".privacy-badge").TextContent));
        Assert.Equal("more/privacy", cut.Find(".privacy-badge").GetAttribute("href"));
        nav.NavigateTo("more/settings");
        cut.WaitForAssertion(() => Assert.Contains("privacy-row", cut.Markup));
        cut.Find(".privacy-row").Click();
        cut.WaitForAssertion(() => Assert.EndsWith("more/privacy", nav.Uri));
        nav.NavigateTo("more");
        cut.WaitForAssertion(() => Assert.Contains("privacy-note-link", cut.Markup));
    }
}

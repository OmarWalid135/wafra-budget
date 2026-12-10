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
            // join.html (household invite page) links to the two app stores: plain <a href> the user taps, never loaded
            // (its own CSP is default-src 'none'; script-src 'self').
            .Where(h => h is not ("join.html: apps.apple.com" or "join.html: play.google.com"))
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

    // ---- W69: one bilingual policy source, shown in-app and published as docs/PRIVACY.md -----------------------

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void DocsPrivacyMatchesTheInAppPolicy(string lang)
    {
        var docs = File.ReadAllText(Path.Combine(Root(), "docs", "PRIVACY.md")).Replace("\r\n", "\n");
        var m = Regex.Match(docs, $@"<!-- policy:{lang}:begin -->\n(.*?)\n<!-- policy:{lang}:end -->", RegexOptions.Singleline);
        Assert.True(m.Success, "policy markers missing for " + lang);
        Assert.Equal(PrivacyPolicy.Source(lang), m.Groups[1].Value.Trim());
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void InAppPolicyHasNoOwnerPlaceholdersAndCoversTheReviewPoints(string lang)
    {
        var src = PrivacyPolicy.Source(lang);
        Assert.DoesNotContain("<owner", src);
        Assert.DoesNotContain("<your-domain", src);
        var blocks = PrivacyPolicy.Parse(src);
        Assert.True(blocks.Count(b => b.Kind == PrivacyPolicy.BlockKind.Heading) >= 8);
        var must = lang == "en"
            ? new[] { "passes the phone number and the reminder draft", "does not save the original SMS text", "the balance the bank reports",
                      "transaction reference", "fingerprint", "IP address, the time and which app files load", "recovery copies",
                      "does not touch files you exported", "at least one reminder is on", "finishes later", "review the choices available" }
            : new[] { "بيعطي رقم التلفون ومسودة التذكير", "ما بتحفظ نص الرسالة الأصلي", "الرصيد اللي بيذكره البنك", "رقم مرجع الحركة",
                      "بصمة", "عنوان IP، الوقت", "نسخ الاسترجاع", "ما بيلمس الملفات اللي صدّرتها", "تذكير واحد على الأقل", "بيكمل بعدين",
                      "لتراجع الاختيارات المتاحة" };
        Assert.All(must, x => Assert.Contains(x, src));
        // W69: no "change any time" promise (UMP decides when the options form is offered)
        Assert.DoesNotContain("any time", src, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>W74: the policy matches what the code does: reminder links (WebLaunchLink: screen + optional record id, entry
    /// type or occurrence date), reminders per platform (phone OS / browser while open / none on desktop) and an accurate
    /// Delete all data (this device, resumed when interrupted, exports and OS backups excluded).</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void PolicyStatesRemindersLinksAndDeletionAccurately(string lang)
    {
        var src = PrivacyPolicy.Source(lang);
        var must = lang == "en"
            ? new[] { "the destination screen and, when needed, a record ID, entry type or occurrence date",
                      "the phone's own system schedules and shows them", "your browser shows them only while Wafra is open",
                      "Desktop app: no reminders", "erases the data Wafra stored on this device or in this browser",
                      "finishes it the next time it starts", "nothing is deleted", "does not touch files you exported" }
            : new[] { "رقم تعريف السجل أو نوع الإدخال أو تاريخ الاستحقاق", "نظام التلفون نفسه بيجدولها",
                      "بس وقت ما تكون وفرة مفتوحة", "تطبيق الكمبيوتر: ما في تذكيرات", "بيمسح البيانات اللي خزّنتها وفرة على هذا الجهاز",
                      "بتكمّله أول ما تشتغل المرة الجاية", "ما بينحذف إشي", "ما بيلمس الملفات اللي صدّرتها" };
        Assert.All(must, x => Assert.Contains(x, src));
        Assert.DoesNotContain(lang == "en" ? "erases everything" : "بيمسح كل إشي", src);
        Assert.DoesNotContain("carry only the screen to open", src);
    }

    // ---- W65: the web launch path carries no SMS text or amounts, and never in a query ---------------------------

    [Theory]
    [InlineData("wafra://sms?text=Purchase%2025.00%20JOD%20at%20Carrefour")]
    [InlineData("wafra://sms/Purchase 25 JOD")]
    [InlineData("wafra://capture/c1")]
    [InlineData("wafra://undo-capture/tx1")]
    [InlineData("wafra://add?amount=25")]
    [InlineData("wafra://add?type=expense&amount=25")]
    [InlineData("wafra://add?note=rent")]
    [InlineData("wafra://debts/d1?amount=100")]
    [InlineData("wafra://income/r1?occurrence=2026-12-01&amount=900")]
    [InlineData("wafra://goals/a b")]
    [InlineData("wafra://settings/../../sms")]
    [InlineData("wafra://settings/backup")]
    [InlineData("https://evil.example/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    public void WebLaunchLinkRefusesPayloads(string link) => Assert.Null(WebLaunchLink.Sanitize(link));

    [Theory]
    [InlineData("wafra://home", "wafra://home")]
    [InlineData("wafra://add", "wafra://add")]
    [InlineData("wafra://add?type=income", "wafra://add?type=income")]
    [InlineData("wafra://recurring/r_1", "wafra://recurring/r_1")]
    [InlineData("wafra://debts/d1", "wafra://debts/d1")]
    [InlineData("wafra://loans/l1", "wafra://loans/l1")]
    [InlineData("wafra://budget/cat_food", "wafra://budget/cat_food")]
    [InlineData("wafra://goals/new", "wafra://goals/new")]
    [InlineData("wafra://income/r1?occurrence=2026-12-01", "wafra://income/r1?occurrence=2026-12-01")]
    [InlineData("wafra://settings/notifications", "wafra://settings/notifications")]
    [InlineData("wafra://wallets", "wafra://wallets")]
    public void WebLaunchLinkKeepsReminderScreens(string link, string expected) => Assert.Equal(expected, WebLaunchLink.Sanitize(link));

    [Fact]
    public void WebColdStartReadsTheFragmentNeverTheQuery()
    {
        Assert.Null(WebLaunchLink.FromUrl("https://x.test/wafra/?link=" + Uri.EscapeDataString("wafra://debts/d1")));
        Assert.Equal("wafra://debts/d1", WebLaunchLink.FromUrl("https://x.test/wafra/#link=" + Uri.EscapeDataString("wafra://debts/d1")));
        Assert.Null(WebLaunchLink.FromUrl("https://x.test/wafra/#link=" + Uri.EscapeDataString("wafra://sms?text=25 JOD")));
    }

    [Fact]
    public void WebSourcesPutTheLaunchLinkInTheFragment()
    {
        var web = Path.Combine(Root(), "src", "Wafra.Web");
        foreach (var sw in new[] { "service-worker.js", "service-worker.published.js" })
        {
            var t = File.ReadAllText(Path.Combine(web, "wwwroot", sw));
            Assert.Contains("'#link='", t);
            Assert.DoesNotContain("?link=", t);
        }
        var svc = File.ReadAllText(Path.Combine(web, "Services", "WebNotificationService.cs"));
        Assert.Contains("WebLaunchLink.FromUrl(nav.Uri)", svc);
        Assert.Contains("WebLaunchLink.Sanitize(link)", svc);
        Assert.DoesNotContain(".Query", svc);
    }
}

/// <summary>The trust message is visible and TRUE per host (W67): web, phone app with/without FCM, desktop app.</summary>
public class PrivacyScreenTests : TestContext
{
    private readonly FailingStore _store = new();

    public enum Host { Web, Phone, PhonePush, Desktop }

    private static HostPrivacyProfile Profile(Host h) => h switch
    {
        Host.Phone => HostPrivacyProfile.Phone(false),
        Host.PhonePush => HostPrivacyProfile.Phone(true),
        Host.Desktop => HostPrivacyProfile.Desktop,
        _ => HostPrivacyProfile.Web,
    };

    private IRenderedComponent<Routes> Start(string lang, Host host, bool onboarded = true)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./_content/Wafra.UI/js/wafra.js");
        Services.AddSingleton<IWafraStore>(_store);
        Services.AddSingleton<IPlatformServices>(new FakePlatform());
        Services.AddSingleton(Profile(host));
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
        var cut = Start(lang, Host.Web, onboarded: false);
        cut.WaitForAssertion(() => Assert.Contains("setup-wizard", cut.Markup));
        if (lang == "en") cut.InvokeAsync(() => Services.GetRequiredService<AppState>().SetLangAsync("en"));
        cut.WaitForAssertion(() => Assert.Contains(text, cut.Find(".privacy-trust-line").TextContent));
        Assert.Single(cut.FindAll(".privacy-trust-line svg"));          // lock icon
        cut.Find(".privacy-trust-more").Click();
        cut.WaitForAssertion(() => Assert.Contains("privacy-panel", cut.Markup));
    }

    [Theory]
    [InlineData("en", Host.Web)]
    [InlineData("en", Host.Phone)]
    [InlineData("en", Host.PhonePush)]
    [InlineData("en", Host.Desktop)]
    [InlineData("ar", Host.Web)]
    [InlineData("ar", Host.Phone)]
    [InlineData("ar", Host.PhonePush)]
    [InlineData("ar", Host.Desktop)]
    public void PrivacyScreenIsTrueForTheHost(string lang, Host host)
    {
        var cut = Start(lang, host);
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        Services.GetRequiredService<NavigationManager>().NavigateTo("more/privacy");
        cut.WaitForAssertion(() => Assert.Contains("privacy-panel", cut.Markup));
        var L = Services.GetRequiredService<Loc>();
        var html = cut.Find(".privacy-panel").TextContent;
        void Has(string k, bool yes) { if (yes) Assert.Contains(L[k], html); else Assert.DoesNotContain(L[k], html); }

        Has("pv_summary", true);       // W69: labelled a summary
        Has("pv_stays_2", true);       // W66: SMS inventory
        Has("pv_you_3", true);         // W63: WhatsApp draft handed over on open
        Has("pv_delete_2", true);

        Has("pv_intro_web", host == Host.Web);
        Has("pv_intro_app", host != Host.Web);
        Has("pv_host_web", host == Host.Web);                    // W65 request-info disclosure
        Has("pv_ads_app_1", host is Host.Phone or Host.PhonePush);
        Has("pv_ads_web", host == Host.Web);
        Has("pv_ads_none", host == Host.Desktop);                // W67: desktop is not "web"
        Has("pv_notif_local", host is Host.Phone or Host.PhonePush);
        Has("pv_notif_web", host == Host.Web);
        Has("pv_notif_none", host == Host.Desktop);
        Has("pv_notif_push", host == Host.PhonePush);            // W68
        Has("pv_delete_push", host == Host.PhonePush);
        Has("pv_you_os_phone", host is Host.Phone or Host.PhonePush);
        Has("pv_you_os_computer", host == Host.Desktop);
        Has("pv_delete_web", host == Host.Web);
        Has("pv_delete_app", host != Host.Web);
        Has("pv_delete_site", host == Host.Web);
        Has("pv_delete_uninstall", host is Host.Phone or Host.PhonePush);
        if (host is Host.Web or Host.Desktop) Assert.DoesNotContain("AdMob", html);
        if (host != Host.PhonePush) Assert.DoesNotContain("Firebase", html);

        cut.Find(".pv-policy-btn").Click();
        cut.WaitForAssertion(() => Assert.Contains("pv-policy-text", cut.Markup));
        var policy = cut.Find(".pv-policy-text");
        // W69: the full policy (same source as docs/PRIVACY.md) is reachable in-app, in the UI language
        var first = PrivacyPolicy.Parse(PrivacyPolicy.Source(lang)).First(b => b.Kind == PrivacyPolicy.BlockKind.Heading).Lines[0];
        Assert.Contains(first, policy.TextContent);
        Assert.NotEmpty(policy.QuerySelectorAll("strong"));
    }

    [Fact]
    public void BadgeOnWalletsAndRowInSettingsOpenThePrivacyScreen()
    {
        var cut = Start("en", Host.Phone);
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

/// <summary>W64/W70/W71: Delete all data purges the device copies BEFORE writing the fresh ledger (new generation) as a
/// first-run save, in the failure-safe order of StagedDeviceDataPurge, and finishes interrupted purges on the next start.</summary>
public class DeleteAllDataTests : TestContext
{
    /// <summary>A store with the same revision + generation CAS as the real ones.</summary>
    private sealed class PurgeStore : IWafraStore
    {
        public WafraState? Saved;
        public long Rev;
        public string Gen = StoreGeneration.Legacy;
        public List<string> Log = [];
        public Task<StoreSnapshot?> LoadAsync() => Task.FromResult(Saved is null ? null : new StoreSnapshot(WafraJson.Clone(Saved), Rev, Gen));
        public Task<long> SaveAsync(WafraState s, long expected, string gen)
        {
            if (expected != Rev || (Rev != 0 && gen != Gen)) throw new StoreConflictException($"expected {expected}/{gen}, stored {Rev}/{Gen}");
            Log.Add("save@" + expected);
            Saved = WafraJson.Clone(s);
            Gen = gen;
            return Task.FromResult(++Rev);
        }
    }

    /// <summary>The real purge order with an in-memory marker and injectable failures.</summary>
    private sealed class FakePurge(PurgeStore store) : StagedDeviceDataPurge
    {
        public string? Marker;
        public bool FailMarker, FailLedger, FailCleanup, FailClear;
        protected override Task<string?> ReadMarkerAsync() => Task.FromResult(Marker);
        protected override Task WriteMarkerAsync(string text)
        {
            if (FailMarker) throw new IOException("marker");
            store.Log.Add(Marker is null ? "marker" : "marker-progress");
            Marker = text;
            return Task.CompletedTask;
        }
        protected override Task ClearMarkerAsync()
        {
            if (FailClear) throw new IOException("clear");
            Marker = null;
            return Task.CompletedTask;
        }
        protected override Task DeleteLedgerAsync()
        {
            if (FailLedger) throw new IOException("locked");
            store.Log.Add("ledger");
            store.Saved = null; store.Rev = 0;  // like the real stores: the ledger file/key is gone
            return Task.CompletedTask;
        }
        protected override Task DeleteLedgerUnlessAsync(string keep)
        {
            if (store.Saved is not null && store.Gen != keep) { store.Log.Add("resume-ledger"); store.Saved = null; store.Rev = 0; }
            return Task.CompletedTask;
        }
        protected override Task CleanupAsync()
        {
            if (FailCleanup) throw new IOException("notifications");
            store.Log.Add("cleanup");
            return Task.CompletedTask;
        }
    }

    private static WafraState Old()
    {
        var s = WafraService.DefaultState("en");
        s.Settings.Onboarded = true;
        s.Settings.Members.Add(new Member { Id = "m1", Name = "OLD" });
        return s;
    }

    private (AppState app, PurgeStore store, FakePurge purge) Make(long rev = 3)
    {
        var store = new PurgeStore { Saved = Old(), Rev = rev, Gen = "oldgen" };
        var purge = new FakePurge(store);
        Services.AddSingleton<IWafraStore>(store);
        Services.AddSingleton<IPlatformServices>(new FakePlatform());
        Services.AddSingleton<IDeviceDataPurge>(purge);
        Services.AddWafraUI();
        return (Services.GetRequiredService<AppState>(), store, purge);
    }

    /// <summary>Another AppState on the same store/purge: a second tab, the headless SMS writer, or the next app start.</summary>
    private static (AppState App, ToastService Toasts) Sibling(PurgeStore store, FakePurge purge)
    {
        var sc = new ServiceCollection();
        sc.AddSingleton<IWafraStore>(store);
        sc.AddSingleton<IPlatformServices>(new FakePlatform());
        sc.AddSingleton<IDeviceDataPurge>(purge);
        sc.AddWafraUI();
        var sp = sc.BuildServiceProvider().CreateScope().ServiceProvider;
        return (sp.GetRequiredService<AppState>(), sp.GetRequiredService<ToastService>());
    }

    private string LastToast() => Services.GetRequiredService<ToastService>().Items.Last().Message;
    private string L(string key) => Services.GetRequiredService<Loc>()[key];

    [Fact]
    public async Task PurgeRunsFirstThenTheFreshLedgerIsAFirstRunSaveOfANewGeneration()
    {
        var (app, store, purge) = Make();
        await app.InitializeAsync();
        Assert.Equal(new ResetResult(ActResult.Saved, false), await app.ResetAllAsync());
        Assert.Equal(["marker", "ledger", "marker-progress", "cleanup", "save@0"], store.Log);
        Assert.Null(purge.Marker);
        Assert.NotEqual("oldgen", store.Gen);
        Assert.DoesNotContain(store.Saved!.Settings.Members, m => m.Name == "OLD");
        Assert.DoesNotContain(app.State.Settings.Members, m => m.Name == "OLD");
        Assert.Equal(L("reset_done"), LastToast());
    }

    [Fact]
    public async Task APurgeThatCannotStartChangesNothingAndSaysSo()
    {
        var (app, store, purge) = Make();
        await app.InitializeAsync();
        purge.FailMarker = true;
        Assert.Equal(new ResetResult(ActResult.Rejected, false), await app.ResetAllAsync());
        Assert.Empty(store.Log);
        Assert.Contains(app.State.Settings.Members, m => m.Name == "OLD");
        Assert.Equal(L("reset_unchanged"), LastToast());
    }

    [Fact]
    public async Task AFailedLedgerDeletionRemovesTheMarkerAndKeepsTheData()
    {
        var (app, store, purge) = Make();
        await app.InitializeAsync();
        purge.FailLedger = true;
        Assert.Equal(new ResetResult(ActResult.Rejected, false), await app.ResetAllAsync());
        Assert.Null(purge.Marker);                    // nothing to resume: the next start must NOT delete the ledger
        Assert.Contains(store.Saved!.Settings.Members, m => m.Name == "OLD");
        Assert.Contains(app.State.Settings.Members, m => m.Name == "OLD");
        Assert.Equal(L("reset_unchanged"), LastToast());
        Assert.False(app.CleanupPending);
    }

    /// <summary>W71: the ledger is gone but a later step (share files / notifications) fails: the UI must not keep showing
    /// the deleted ledger, the result and message say "deleted, finishing later", and the next start finishes.</summary>
    [Fact]
    public async Task APartialPurgeInstallsTheFreshLedgerAndTheNextStartFinishesTheCleanup()
    {
        var (app, store, purge) = Make();
        await app.InitializeAsync();
        purge.FailCleanup = true;
        Assert.Equal(new ResetResult(ActResult.Saved, true), await app.ResetAllAsync());
        Assert.True(app.CleanupPending);
        Assert.DoesNotContain(app.State.Settings.Members, m => m.Name == "OLD");
        Assert.DoesNotContain(store.Saved!.Settings.Members, m => m.Name == "OLD");
        Assert.Equal(L("reset_partial"), LastToast());
        Assert.Equal(DataPurgeMarker.Parse(purge.Marker)!, new DataPurgeMarker(store.Gen, LedgerDeleted: true));
        var fresh = store.Gen;

        // the user adds an entry to the fresh ledger, then the app restarts
        await app.ActAsync(s => s.Settings.Members.Add(new Member { Id = "m2", Name = "NEW" }));
        purge.FailCleanup = false;
        var (next, _) = Sibling(store, purge);
        await next.InitializeAsync();
        Assert.Null(purge.Marker);
        Assert.False(next.CleanupPending);
        Assert.Equal(fresh, store.Gen);                                       // the fresh ledger was kept...
        Assert.Contains(next.State.Settings.Members, m => m.Name == "NEW");  // ...with what was added since
        Assert.DoesNotContain("resume-ledger", store.Log);
    }

    /// <summary>W71: the app was killed after the marker was written but before the old ledger was deleted: the next start
    /// deletes it (the user confirmed), then shows a first run.</summary>
    [Fact]
    public async Task AnInterruptedPurgeDeletesTheOldLedgerOnTheNextStart()
    {
        var (_, store, purge) = Make();
        purge.Marker = new DataPurgeMarker("freshgen", LedgerDeleted: false).Serialize();
        var (next, _) = Sibling(store, purge);
        await next.InitializeAsync();
        Assert.Contains("resume-ledger", store.Log);
        Assert.Null(purge.Marker);
        Assert.DoesNotContain(next.State.Settings.Members, m => m.Name == "OLD");
        Assert.False(next.State.Settings.Onboarded);
    }

    [Fact]
    public async Task AResumeNeverDeletesTheFreshLedger()
    {
        var (_, store, purge) = Make();
        store.Gen = "freshgen";
        purge.Marker = new DataPurgeMarker("freshgen", LedgerDeleted: false).Serialize();
        var (next, _) = Sibling(store, purge);
        await next.InitializeAsync();
        Assert.DoesNotContain("resume-ledger", store.Log);
        Assert.Contains(next.State.Settings.Members, m => m.Name == "OLD");
        Assert.Null(purge.Marker);
    }

    /// <summary>W70 repro: old ledger at revision 1, Delete all data, fresh ledger saved at revision 1; a stale tab / SMS
    /// sibling that loaded the OLD ledger (revision 1) saves: refused, the old data does not come back.</summary>
    [Fact]
    public async Task AStaleSiblingCannotSaveTheDeletedLedgerOverTheFreshOne()
    {
        var (app, store, purge) = Make(rev: 1);
        await app.InitializeAsync();
        var (stale, _) = Sibling(store, purge);
        await stale.InitializeAsync();                                   // holds old ledger, revision 1
        Assert.Contains(stale.State.Settings.Members, m => m.Name == "OLD");

        Assert.Equal(ActResult.Saved, (await app.ResetAllAsync()).Act);
        Assert.Equal(1, store.Rev);                                     // fresh ledger: revision 1 again

        Assert.Equal(ActResult.AppliedNotSaved, await stale.ActAsync(s => s.Settings.Currency = s.Settings.Currency));
        Assert.Equal(SaveFailure.Conflict, stale.LastSaveFailure);
        Assert.Equal(1, store.Rev);
        Assert.DoesNotContain(store.Saved!.Settings.Members, m => m.Name == "OLD");
    }

    /// <summary>W70/W72: a sibling that reloads after the ledger was deleted elsewhere shows a fresh ledger, not the old one.</summary>
    [Fact]
    public async Task ASiblingReloadingAfterTheDeletionDropsTheOldData()
    {
        var (_, store, purge) = Make();
        var (other, _) = Sibling(store, purge);
        await other.InitializeAsync();
        store.Saved = null; store.Rev = 0;     // deleted by another tab
        await other.ReloadAsync();
        Assert.DoesNotContain(other.State.Settings.Members, m => m.Name == "OLD");
    }
}

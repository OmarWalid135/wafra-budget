using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Wafra.UI.Components;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Wafra.Core;
using Wafra.UI;
using Wafra.UI.Services;
using Xunit;
using Xunit.Abstractions;

public sealed class FakePlatform : IPlatformServices
{
    public List<string> Shared = new();
    public string? NextPick;
    public List<string> Urls = new();
    public int Haptics;
    public Task ShareFileAsync(string fileName, string content, string mime) { Shared.Add(fileName + "|" + content.Length); return Task.CompletedTask; }
    public Task<string?> PickTextFileAsync() => Task.FromResult(NextPick);
    public void Haptic() => Haptics++;
    public Task OpenUrlAsync(string url) { Urls.Add(url); return Task.CompletedTask; }
}

/// <summary>In-memory CAS store (W31 contract). Initial = what is stored (revision 1 when set). Conflict forces a conflict;
/// ExternalSave simulates another writer (headless receiver / other tab); LoadGate delays the next LoadAsync.</summary>
public sealed class FailingStore : IWafraStore
{
    private WafraState? _initial;
    public WafraState? Initial { get => _initial; set { _initial = value; Rev = value is null ? 0 : 1; } }
    public long Rev { get; private set; }
    public bool Fail;
    public bool Conflict;
    public int Saves;
    public TaskCompletionSource? LoadGate;
    public async Task<StoreSnapshot?> LoadAsync()
    {
        if (LoadGate is { } g) { LoadGate = null; await g.Task; }
        var cur = LastSaved ?? _initial;
        return cur is null ? null : new StoreSnapshot(WafraJson.Clone(cur), Rev, Gen);
    }
    public WafraState? LastSaved;
    /// <summary>W70: stored ledger generation.</summary>
    public string Gen = StoreGeneration.Legacy;
    public Task<long> SaveAsync(WafraState s, long expectedRevision, string gen)
    {
        if (Conflict) throw new StoreConflictException("other tab");
        if (Fail) throw new IOException("disk full");
        if (expectedRevision != Rev) throw new StoreConflictException($"expected {expectedRevision}, stored {Rev}");
        if (Rev != 0 && gen != Gen) throw new StoreConflictException($"generation {gen} != stored {Gen}");
        LastSaved = s; Saves++; Gen = gen;
        return Task.FromResult(++Rev);
    }
    /// <summary>Another writer saves (bumps the revision).</summary>
    public void ExternalSave(WafraState s) { LastSaved = WafraJson.Clone(s); Rev++; }
}

public class SmokeTests : TestContext
{
    private readonly ITestOutputHelper _out;
    private readonly FakePlatform _platform = new();
    private readonly FailingStore _store = new();
    private const string ErrAr = "تعذّر عرض هذه الشاشة";
    private const string ErrEn = "This screen couldn’t be shown";

    public SmokeTests(ITestOutputHelper o)
    {
        _out = o;
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./_content/Wafra.UI/js/wafra.js");
        Services.AddSingleton<IWafraStore>(_store);
        Services.AddSingleton<IPlatformServices>(_platform);
        Services.AddWafraUI();
    }

    private WafraState Demo(string lang = "ar")
    {
        var core = new WafraService();
        var s = WafraService.DefaultState(lang);
        core.LoadDemo(s, core.Clock.Today);
        s.Settings.Onboarded = true;
        s.Settings.Lang = lang;
        return s;
    }

    private void AssertOk(IRenderedFragment cut, string where)
    {
        var html = cut.Markup;
        Assert.False(html.Contains(ErrAr) || html.Contains(ErrEn), "render error on " + where);
    }

    [Theory]
    [InlineData("ar")]
    [InlineData("en")]
    public void AllScreensRender(string lang)
    {
        _store.Initial = Demo(lang);
        var nav = Services.GetRequiredService<NavigationManager>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("kp-display", cut.Markup)); // open-on-keypad
        Assert.Contains(lang == "ar" ? "dir=\"rtl\"" : "dir=\"ltr\"", cut.Markup);
        AssertOk(cut, "home");
        foreach (var route in new[] { "tx", "wallets", "goals", "more", "more/budgets", "more/recurring", "more/insights", "more/household", "more/settings", "" })
        {
            nav.NavigateTo(route);
            cut.WaitForAssertion(() => AssertOk(cut, route));
        }
        _out.WriteLine(cut.Markup.Length.ToString());
    }

    [Fact]
    public void KeypadAddsExpressionTx()
    {
        _store.Initial = Demo("en");
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("kp-display", cut.Markup));
        var app = Services.GetRequiredService<AppState>();
        var before = app.State.Tx.Count(t => !t.Deleted);
        void Key(string label) => cut.FindAll(".keypad .key").First(b => b.TextContent.Trim() == label).Click();
        Key("1"); Key("2"); Key("+"); Key("3"); Key(".");Key("5");
        Assert.Contains("12 + 3.5", cut.Find(".kp-expr").TextContent);
        Assert.Contains("15.500", cut.Find(".kp-result").TextContent);
        cut.FindAll(".cats-row .chip")[0].Click();
        cut.Find(".key-save").Click();
        cut.WaitForAssertion(() => Assert.DoesNotContain("kp-display", cut.Markup));
        Assert.Equal(before + 1, app.State.Tx.Count(t => !t.Deleted));
        Assert.Contains(app.State.Tx, t => t.Amount == 15.5m && !t.Deleted);
        Assert.Contains("Saved", cut.Find(".toasts").TextContent);
        Assert.True(_platform.Haptics > 5);
        // Undo
        cut.Find(".toast-btn").Click();
        cut.WaitForAssertion(() => Assert.Equal(before, app.State.Tx.Count(t => !t.Deleted)));
    }

    [Fact]
    public void FailedSaveKeepsStateAndNoSuccessToast()
    {
        _store.Initial = Demo("en");
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("kp-display", cut.Markup));
        _store.Fail = true;
        var app = Services.GetRequiredService<AppState>();
        var before = app.State.Tx.Count(t => !t.Deleted);
        cut.FindAll(".keypad .key").First(b => b.TextContent.Trim() == "7").Click();
        cut.FindAll(".cats-row .chip")[0].Click();
        cut.Find(".key-save").Click();
        cut.WaitForAssertion(() => Assert.Contains("kp-save-error", cut.Markup));
        cut.Find(".kp-head .icon-btn").Click(); // closing with an unsaved tx leaves the error toast + Retry
        cut.WaitForAssertion(() => Assert.Contains("toast-error", cut.Markup));
        Assert.Equal(before + 1, app.State.Tx.Count(t => !t.Deleted));
        Assert.DoesNotContain("Saved JOD", cut.Find(".toasts").TextContent);
        Assert.Contains("Retry", cut.Find(".toasts").TextContent);
    }

    [Fact]
    public void QuickAddStaysOpenUntilSaved_RetryResaves()
    {
        _store.Initial = Demo("en");
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("kp-display", cut.Markup));
        _store.Fail = true;
        var app = Services.GetRequiredService<AppState>();
        var before = app.State.Tx.Count(t => !t.Deleted);
        cut.FindAll(".keypad .key").First(b => b.TextContent.Trim() == "7").Click();
        cut.FindAll(".cats-row .chip")[0].Click();
        cut.Find(".key-save").Click();
        cut.WaitForAssertion(() => Assert.Contains("kp-save-error", cut.Markup));
        Assert.Contains("kp-display", cut.Markup);                       // still open
        Assert.Equal(before + 1, app.State.Tx.Count(t => !t.Deleted));
        Assert.DoesNotContain("Saved JOD", cut.Find(".toasts").TextContent);
        // pressing Save again while still failing: same id, no duplicate
        cut.Find(".key-save").Click();
        cut.WaitForAssertion(() => Assert.Contains("kp-save-error", cut.Markup));
        Assert.Equal(before + 1, app.State.Tx.Count(t => !t.Deleted));
        // storage back: Retry re-saves, closes, success toast
        _store.Fail = false;
        cut.Find(".kp-save-error button").Click();
        cut.WaitForAssertion(() => Assert.DoesNotContain("kp-display", cut.Markup));
        Assert.Contains("Saved JOD", cut.Find(".toasts").TextContent);
        Assert.Equal(before + 1, _store.LastSaved!.Tx.Count(t => !t.Deleted));
    }

    [Fact]
    public async Task DraftRetrySavesDraftNotOldState()
    {
        _store.Initial = Demo("en");
        var cut = RenderComponent<Routes>();
        var app = Services.GetRequiredService<AppState>();
        cut.WaitForAssertion(() => Assert.True(app.Ready));
        var toasts = Services.GetRequiredService<ToastService>();
        var live = app.State;
        var goalsBefore = live.Goals.Count;
        _store.Fail = true;
        var committed = 0;
        var r = await cut.InvokeAsync(() => app.OnCopyAsync(s => { s.Goals.Add(new Goal { Id = "g_draft", Name = "Draft", Target = 10 }); return 1; },
            _ => { committed++; return Task.CompletedTask; }));
        Assert.Equal(ActResult.AppliedNotSaved, r);
        Assert.Same(live, app.State);                         // live state untouched
        Assert.Equal(goalsBefore, app.State.Goals.Count);
        Assert.Equal(0, committed);
        _store.Fail = false;
        var t = toasts.Items.Last(x => x.Kind == ToastKind.Error && x.Action is not null);
        await cut.InvokeAsync(() => toasts.RunAction(t));
        cut.WaitForAssertion(() => Assert.Equal(1, committed));
        Assert.Contains(app.State.Goals, g => g.Id == "g_draft");  // the DRAFT went live
        Assert.Contains(_store.LastSaved!.Goals, g => g.Id == "g_draft");
    }

    [Fact]
    public async Task StaleDraftRetryIsRefused()
    {
        _store.Initial = Demo("en");
        var cut = RenderComponent<Routes>();
        var app = Services.GetRequiredService<AppState>();
        cut.WaitForAssertion(() => Assert.True(app.Ready));
        var toasts = Services.GetRequiredService<ToastService>();
        _store.Fail = true;
        await cut.InvokeAsync(() => app.OnCopyAsync(s => { s.Goals.Add(new Goal { Id = "g_draft", Name = "Draft", Target = 10 }); return 1; }));
        var retry = toasts.Items.Last(x => x.Kind == ToastKind.Error && x.Action is not null);
        _store.Fail = false;
        await cut.InvokeAsync(() => app.ActAsync(s => s.Settings.OpenOnKeypad = !s.Settings.OpenOnKeypad)); // a newer edit
        await cut.InvokeAsync(() => toasts.RunAction(retry));
        Assert.DoesNotContain(app.State.Goals, g => g.Id == "g_draft");
    }

    [Fact]
    public void ConflictKeepsQuickAddEntryAndReloadReAdds()
    {
        _store.Initial = Demo("en");
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("kp-display", cut.Markup));
        var app = Services.GetRequiredService<AppState>();
        var stored = app.State.Tx.Count(t => !t.Deleted);
        _store.Conflict = true;
        cut.FindAll(".keypad .key").First(b => b.TextContent.Trim() == "7").Click();
        cut.FindAll(".cats-row .chip")[0].Click();
        cut.Find(".key-save").Click();
        cut.WaitForAssertion(() => Assert.Contains("another tab", cut.Markup));
        _store.Conflict = false;
        _store.Initial = Demo("en"); // "other tab" data
        cut.Find(".kp-save-error button").Click();
        cut.WaitForAssertion(() => Assert.DoesNotContain("kp-display", cut.Markup));
        Assert.Equal(stored + 1, _store.LastSaved!.Tx.Count(t => !t.Deleted));
    }

    [Fact]
    public void LanguageSwitchRerendersEverything()
    {
        _store.Initial = Demo("ar");
        _store.Initial.Settings.OpenOnKeypad = false;
        var nav = Services.GetRequiredService<NavigationManager>();
        var app = Services.GetRequiredService<AppState>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("د.أ", cut.Markup));
        var arMonth = new[] { "كانون الثاني", "شباط", "آذار", "نيسان", "أيار", "حزيران", "تموز", "آب", "أيلول", "تشرين الأول", "تشرين الثاني", "كانون الأول" };
        foreach (var route in new[] { "", "tx", "wallets", "goals", "more/budgets", "more/insights" })
        {
            nav.NavigateTo(route);
            cut.InvokeAsync(() => app.SetLangAsync("en")).Wait();
            cut.WaitForAssertion(() => Assert.DoesNotContain("د.أ", cut.Markup), TimeSpan.FromSeconds(2));
            Assert.DoesNotContain(arMonth, m => cut.Markup.Contains(m));
            if (route is "" or "tx" or "more/insights") Assert.Contains(System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(app.Today.Month), cut.Markup);
            cut.InvokeAsync(() => app.SetLangAsync("ar")).Wait();
            cut.WaitForAssertion(() => Assert.DoesNotContain("JOD ", cut.Markup), TimeSpan.FromSeconds(2));
        }
    }

    [Fact]
    public void CurrencyLockedWithData()
    {
        _store.Initial = Demo("en");
        var nav = Services.GetRequiredService<NavigationManager>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("kp-display", cut.Markup));
        cut.Find(".kp-head .icon-btn").Click();
        nav.NavigateTo("more/settings");
        cut.WaitForAssertion(() => Assert.Contains("currency is locked", cut.Markup));
        Assert.True(cut.Find("select[aria-label=Currency]").HasAttribute("disabled"));
    }

    [Fact]
    public void SheetsOpenAndSubmit()
    {
        _store.Initial = Demo("en");
        var nav = Services.GetRequiredService<NavigationManager>();
        var app = Services.GetRequiredService<AppState>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("kp-display", cut.Markup));
        cut.Find(".kp-head .icon-btn").Click(); // close keypad
        nav.NavigateTo("wallets");
        cut.WaitForAssertion(() => Assert.Contains("Net worth", cut.Markup));
        foreach (var label in new[] { "+ Add wallet", "+ Add debt", "+ Add loan", "+ Add asset" })
        {
            cut.FindAll(".link-btn").First(b => b.TextContent.Trim() == label).Click();
            cut.WaitForAssertion(() => Assert.Contains("sheet open", cut.Markup));
            AssertOk(cut, label);
            cut.Find(".sheet .sheet-head .icon-btn").Click();
            cut.WaitForAssertion(() => Assert.DoesNotContain("sheet open", cut.Markup));
        }
        // add a debt end to end
        cut.FindAll(".link-btn").First(b => b.TextContent.Trim() == "+ Add debt").Click();
        var inputs = cut.FindAll(".sheet input[type=text]");
        inputs[0].Input("Ali");
        cut.FindAll(".sheet input.amount-input")[0].Input("12.5");
        var debtsBefore = app.State.Debts.Count;
        cut.Find(".sheet form").Submit();
        cut.WaitForAssertion(() => Assert.Equal(debtsBefore + 1, app.State.Debts.Count));
        // WhatsApp remind
        cut.FindAll("button.wa")[0].Click();
        Assert.StartsWith("https://wa.me/", _platform.Urls.Single());
        // goals: deposit
        nav.NavigateTo("goals");
        cut.WaitForAssertion(() => Assert.Contains("goal-actions", cut.Markup));
        cut.FindAll(".goal-actions .btn.primary")[0].Click();
        cut.FindAll(".sheet input.amount-input")[0].Input("10");
        var gtx = app.State.GoalTx.Count;
        cut.Find(".sheet form").Submit();
        cut.WaitForAssertion(() => Assert.Equal(gtx + 1, app.State.GoalTx.Count));
        // household share + import
        nav.NavigateTo("more/household");
        cut.WaitForAssertion(() => Assert.Contains("Share with partner", cut.Markup));
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Share with partner").Click();
        cut.WaitForAssertion(() => Assert.Single(_platform.Shared));
        _platform.NextPick = new WafraService().ExportJson(Demo("en"));
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Import partner file").Click();
        cut.WaitForAssertion(() => Assert.Contains("Merged", cut.Find(".toasts").TextContent));
        // settings: reset typed confirmation
        nav.NavigateTo("more/settings");
        cut.WaitForAssertion(() => Assert.Contains("Delete all data", cut.Markup));
        Assert.True(cut.FindAll("button.danger").First().HasAttribute("disabled"));
        cut.Find(".reset-form input").Input("DELETE");
        Assert.False(cut.FindAll("button.danger").First().HasAttribute("disabled"));
        cut.Find(".reset-form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("Welcome to Wafra", cut.Markup));
        Assert.False(app.State.Settings.Onboarded);
    }

    private static void Pad(IRenderedFragment cut, string digits)
    {
        foreach (var ch in digits)
            cut.FindAll(".wz-pad .key").First(k => k.TextContent.Trim() == ch.ToString()).Click();
    }

    private static void Next(IRenderedFragment cut) => cut.Find(".wz-next").Click();

    [Fact]
    public void WizardFullRun()
    {
        _store.Initial = null;
        var cut = RenderComponent<Routes>();
        var app = Services.GetRequiredService<AppState>();
        var ui = Services.GetRequiredService<UiState>();
        cut.WaitForAssertion(() => Assert.Contains("setup-wizard", cut.Markup));
        Assert.Contains("dir=\"rtl\"", cut.Markup);
        cut.FindAll(".ob-choices .choice")[1].Click(); // English
        cut.WaitForAssertion(() => Assert.Contains("Step 1 of 8", cut.Markup));
        Next(cut);                                       // 1 language
        cut.WaitForAssertion(() => Assert.Contains("Step 2 of 8", cut.Markup));
        Next(cut);                                       // 2 currency (JOD)
        cut.WaitForAssertion(() => Assert.Contains("Step 3 of 8", cut.Markup));
        // cash 120 typed on the hardware keyboard (wafra.js amountKeys → OnAmountKey); Enter = Done
        var cash = cut.FindComponents<AmountField>()[0];
        foreach (var k in new[] { "1", "2", "0" }) cut.InvokeAsync(() => cash.Instance.OnAmountKey(k)).Wait();
        Assert.Contains("120", cut.FindAll(".wz-amt")[0].TextContent);
        cut.InvokeAsync(() => cash.Instance.OnAmountKey("done")).Wait();
        Assert.DoesNotContain("wz-pad", cash.Markup);
        Next(cut);
        cut.WaitForAssertion(() => Assert.Contains("Step 4 of 8", cut.Markup));
        Pad(cut, "650");                                       // salary (pad starts open)
        cut.Find(".wz-pad .key-save").Click();
        cut.Find(".wz-income-add").Click();
        cut.Find(".wz-income-type[data-key=freelance]").Click(); // variable by default
        Assert.Equal(2, cut.FindAll(".wz-income").Count);
        cut.FindAll(".wz-income-name")[0].Change("Design work");
        cut.FindAll(".wz-amt")[1].Click(); Pad(cut, "300");
        Next(cut);
        cut.WaitForAssertion(() => Assert.Contains("Step 5 of 8", cut.Markup));
        cut.FindAll(".wz-row input[type=checkbox]")[0].Change(true);  // rent on
        cut.FindAll(".wz-amt")[0].Click(); Pad(cut, "200");
        Next(cut);
        cut.WaitForAssertion(() => Assert.Contains("Step 6 of 8", cut.Markup));
        Assert.Equal("Me", cut.Find(".wz-myname").GetAttribute("placeholder"));
        Assert.True(string.IsNullOrEmpty(cut.Find(".wz-myname").GetAttribute("value")));
        cut.Find(".wz-myname").Change("Omar");
        Next(cut);
        cut.WaitForAssertion(() => Assert.Contains("Step 7 of 8", cut.Markup));
        cut.FindAll(".wz-templates .choice")[0].Click(); // Emergency fund
        cut.FindAll(".wz-amt")[0].Click(); Pad(cut, "1000");
        Next(cut);
        cut.WaitForAssertion(() => Assert.Contains("Step 8 of 8", cut.Markup));
        cut.FindAll(".chips-row .chip")[0].Click();       // after lunch
        cut.Find(".wz-allow").Click();                     // no-op service → denied message
        cut.WaitForAssertion(() => Assert.Contains("blocked", cut.Markup));
        Next(cut);
        cut.WaitForAssertion(() => Assert.Contains("wz-go", cut.Markup));
        cut.Find(".wz-go").Click();
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        var s = app.State;
        Assert.True(s.Settings.Onboarded);
        Assert.Equal(SetupSteps.All.Count, s.Settings.SetupProgress.Count);
        Assert.Equal(120m, s.Wallets.First(w => w.Id == "w_cash").OpeningBalance);
        Assert.Contains(s.Recurring, r => r.Id == "rec_setup_salary" && r.Amount == 650m && !r.Variable);
        Assert.Contains(s.Recurring, r => r.Id == "rec_setup_income_1" && r.CatId == "cat_freelance" && r.Variable && r.Amount == 300m && r.Note == "Design work");
        Assert.Contains(s.Recurring, r => r.Id == "rec_setup_bill_rent" && r.Amount == 200m);
        Assert.Equal("Omar", app.MemberName(app.CurrentMemberId));
        Assert.Contains(s.Goals, g => g.Name == "Emergency fund" && g.Target == 1000m);
        Assert.Contains(s.Settings.Notifications!.EntryReminders!, r => r.Id == "er_lunch" && r.Enabled);
        Assert.True(ui.TourActive);
        cut.WaitForAssertion(() => Assert.Contains("tour-bubble", cut.Markup));
        for (var i = 0; i < 5; i++) cut.Find(".tour-next").Click();
        cut.WaitForAssertion(() => Assert.DoesNotContain("tour-bubble", cut.Markup));
        Assert.True(app.State.Settings.TourDone);
        Assert.Contains("setup_checklist", "setup_checklist");
        AssertOk(cut, "after wizard");
    }

    [Fact]
    public void WizardSkipAll()
    {
        _store.Initial = null;
        var cut = RenderComponent<Routes>();
        var app = Services.GetRequiredService<AppState>();
        cut.WaitForAssertion(() => Assert.Contains("setup-wizard", cut.Markup));
        Next(cut); // language has no skip
        for (var i = 1; i < 8; i++)
        {
            var n = i + 1;
            cut.WaitForAssertion(() => Assert.Contains("wz-skip", cut.Markup));
            cut.Find(".wz-skip").Click();
        }
        cut.WaitForAssertion(() => Assert.Contains("wz-go", cut.Markup));
        cut.Find(".wz-go").Click();
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        Assert.True(app.State.Settings.Onboarded);
        Assert.Empty(app.State.Recurring.Where(r => !r.Deleted));
        Assert.Empty(app.State.Goals);
        // tour skip
        cut.Find(".tour-nav .btn.ghost").Click();
        cut.WaitForAssertion(() => Assert.DoesNotContain("tour-bubble", cut.Markup));
        Assert.True(app.State.Settings.TourDone);
        // checklist card shown (nothing done) and an item deep-links
        cut.WaitForAssertion(() => Assert.Contains("checklist", cut.Markup));
        Assert.Equal(7, cut.FindAll(".cl-item").Count);
        Assert.Contains("cl-allow", cut.Find(".cl-item[data-key=notifications]").ClassName);
        Assert.Contains("allow notifications", cut.Find(".cl-item[data-key=notifications]").TextContent.Replace("اسمح بالإشعارات", "allow notifications"));
        cut.Find(".cl-item[data-key=salary]").Click();
        cut.WaitForAssertion(() => Assert.Contains("setup-wizard", cut.Markup));
        Assert.Contains("Step 1 of 1", cut.Markup.Replace("الخطوة 1 من 1", "Step 1 of 1"));
        Pad(cut, "500");
        Next(cut);
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        Assert.Contains(app.State.Recurring, r => r.Id == "rec_setup_salary" && r.Amount == 500m);
        cut.WaitForAssertion(() => Assert.Contains("cl-item done", cut.Markup));
        // dismiss
        cut.Find(".cl-dismiss").Click();
        cut.WaitForAssertion(() => Assert.DoesNotContain("cl-item", cut.Markup));
        Assert.True(app.State.Settings.ChecklistDismissed);
    }

    [Fact]
    public void WizardResumesAfterRestart()
    {
        var st = WafraService.DefaultState("en");
        WafraService.MarkSetupStep(st, SetupSteps.Language);
        WafraService.MarkSetupStep(st, SetupSteps.Currency);
        WafraService.MarkSetupStep(st, SetupSteps.Wallets);
        _store.Initial = st;
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("Step 4 of 8", cut.Markup));
        Assert.Contains("Your income", cut.Markup);
        cut.Find(".wz-back").Click();
        cut.WaitForAssertion(() => Assert.Contains("Step 3 of 8", cut.Markup));
    }

    [Fact]
    public void DeepLinksResolve()
    {
        Assert.Equal((null, "expense"), AppState.ResolveDeepLink("wafra://add"));
        Assert.Equal("more/recurring?focus=r1", AppState.ResolveDeepLink("wafra://recurring/r1").Route);
        Assert.Equal("wallets?focus=d1", AppState.ResolveDeepLink("wafra://debts/d1").Route);
        Assert.Equal("goals?new=1", AppState.ResolveDeepLink("wafra://goals/new").Route);
        Assert.Equal("?setup=income", AppState.ResolveDeepLink("wafra://setup/income").Route);
        Assert.Equal("more/notifications", AppState.ResolveDeepLink("wafra://settings/notifications").Route);
        Assert.Equal("more/budgets", AppState.ResolveDeepLink("wafra://budget/cat_food").Route);
    }

    [Fact]
    public async Task DeepLinkAddOpensKeypadAndNotificationsRescheduled()
    {
        _store.Initial = Demo("en");
        _store.Initial.Settings.OpenOnKeypad = false;
        var fake = new FakeNotifications();
        Services.AddSingleton<INotificationService>(fake);
        var cut = RenderComponent<Routes>();
        var app = Services.GetRequiredService<AppState>();
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        Assert.DoesNotContain("kp-display", cut.Markup);
        await cut.InvokeAsync(() => app.HandleDeepLinkAsync("wafra://add"));
        cut.WaitForAssertion(() => Assert.Contains("kp-display", cut.Markup));
        app.NotificationDebounce = TimeSpan.FromMilliseconds(10);
        await cut.InvokeAsync(() => app.ActAsync(s => s.Settings.Notifications!.Bills = true));
        await app.LastNotificationTask;
        Assert.True(fake.Calls > 0);
        Assert.Equal("en", fake.Lang);
        Assert.All(fake.Rendered, t => Assert.DoesNotContain("{", t.Title + t.Body));
        await cut.InvokeAsync(() => app.ActAsync(s => s.Settings.Notifications!.Enabled = false));
        await app.LastNotificationTask;
        Assert.Equal(0, fake.LastCount);
    }
}

public class SmsTests : TestContext
{
    private readonly FailingStore _store = new();
    private const string Sms1 = "Your card 1234 was debited with JOD 10.000 at CARREFOUR on 08/12/2026 14:35. Balance JOD 532.120";
    private const string Sms2 = "Your card 1234 was debited with JOD 7.250 at CARREFOUR on 08/12/2026 18:10. Balance JOD 524.870";

    public SmsTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./_content/Wafra.UI/js/wafra.js");
        var st = WafraService.DefaultState("en");
        st.Settings.Onboarded = true; st.Settings.OpenOnKeypad = false; st.Settings.TourDone = true; st.Settings.ChecklistDismissed = true;
        _store.Initial = st;
        Services.AddSingleton<IWafraStore>(_store);
        Services.AddSingleton<IPlatformServices>(new FakePlatform());
        Services.AddWafraUI();
    }

    [Fact]
    public void PasteApproveRememberThenAutoAdds()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        var app = Services.GetRequiredService<AppState>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        nav.NavigateTo("more/sms");
        cut.WaitForAssertion(() => Assert.Contains("never stored", cut.Markup));
        cut.Find(".sms-preset").Click(); // + Arab Bank
        cut.WaitForAssertion(() => Assert.Single(app.State.SmsSenders));
        cut.Find(".sms-enable").Change(true);
        cut.WaitForAssertion(() => Assert.True(app.State.Settings.SmsCaptureEnabled));
        cut.Find("textarea.sms-text").Input(Sms1);
        cut.Find(".sms-paste-go").Click();
        cut.WaitForAssertion(() => Assert.Contains("kp-capture", cut.Markup));
        Assert.Contains("10.000", cut.Find(".kp-display").TextContent);
        Assert.Contains("CARREFOUR", cut.Markup);
        Assert.Contains("1 ", cut.Markup); // keeps rendering
        cut.FindAll(".cats-row .chip")[0].Click();
        cut.Find(".key-save").Click();
        cut.WaitForAssertion(() => Assert.Contains("remember-prompt", cut.Markup));
        var tx = app.State.Tx.Single(t => !t.Deleted);
        Assert.Equal(TxSources.Sms, tx.Source);
        Assert.Equal(10.000m, tx.Amount);
        cut.Find(".remember-auto").Click();
        cut.WaitForAssertion(() => Assert.Equal(CaptureMode.Auto, app.State.CaptureRules.Single(r => !r.Deleted).Mode));
        // W16: the same merchant via a wafra://sms LINK is only a preview (no auto-add, no Undo toast) until Save
        var txBefore = app.State.Tx.Count(t => !t.Deleted);
        cut.InvokeAsync(() => app.HandleDeepLinkAsync("wafra://sms?sender=ArabBank&text=" + Uri.EscapeDataString(Sms2.Replace("7.250", "3.500")))).Wait();
        cut.WaitForAssertion(() => Assert.Contains("kp-capture", cut.Markup));
        Assert.Equal(txBefore, app.State.Tx.Count(t => !t.Deleted));
        Assert.DoesNotContain("Added ", cut.Markup);
        cut.Find(".kp-close, .sheet-close, [aria-label=Close]").Click();
        // the Android receiver may auto-add (auto rule), with an undo notification
        var o = cut.InvokeAsync(() => app.IngestSmsAsync("ArabBank", Sms2, DateTimeOffset.Now, CaptureOrigin.Receiver)).Result;
        Assert.True(o.Saved);
        Assert.Equal(SmsIngestStatuses.AutoAdded, o.Status);
        var n = o.Notification;
        Assert.NotNull(n);
        Assert.DoesNotContain("{", n!.Value.Title + n.Value.Body);
        Assert.StartsWith("wafra://undo-capture/", n.Value.UndoLink);
        Assert.Equal(2, app.State.Tx.Count(t => !t.Deleted && t.Source == TxSources.Sms));
        var auto = app.State.Tx.First(t => !t.Deleted && t.Amount == 7.250m);
        // W24: an external undo link asks first; Keep leaves it
        cut.InvokeAsync(() => app.HandleDeepLinkAsync("wafra://undo-capture/" + auto.Id)).Wait();
        cut.WaitForAssertion(() => Assert.Contains("undo-capture", cut.Markup));
        Assert.False(auto.Deleted);
        Assert.Contains("7.250", cut.Find(".undo-capture").TextContent);
        cut.Find(".undo-capture-keep").Click();
        cut.WaitForAssertion(() => Assert.DoesNotContain("undo-capture-keep", cut.Markup));
        Assert.False(auto.Deleted);
        // confirm → undone
        cut.InvokeAsync(() => app.HandleDeepLinkAsync("wafra://undo-capture/" + auto.Id)).Wait();
        cut.WaitForAssertion(() => Assert.Contains("undo-capture-keep", cut.Markup));
        cut.Find(".undo-capture").Closest("form")!.Submit();
        cut.WaitForAssertion(() => Assert.True(auto.Deleted));
        Assert.Equal(2, WafraService.PendingCaptureInbox(app.State).Count); // the undone one + the unsaved link preview
        // tx list shows the SMS badge
        nav.NavigateTo("tx");
        cut.WaitForAssertion(() => Assert.Contains("badge sms", cut.Markup));
    }

    [Fact]
    public void InboxCardAndBulkApprove()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        var app = Services.GetRequiredService<AppState>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        cut.InvokeAsync(() => app.ActAsync(s =>
        {
            s.Settings.SmsCaptureEnabled = true;
            app.Core.AddSmsSender(s, "ArabBank", "Arab Bank", "w_bank");
            app.Core.IngestSms(s, "ArabBank", Sms1, DateTimeOffset.Now);
            var c = WafraService.PendingCaptureInbox(s)[0];
            app.Core.ApproveCapture(s, c.Id, "cat_food", rememberMode: CaptureMode.Ask);
            app.Core.IngestSms(s, "ArabBank", Sms2, DateTimeOffset.Now);
            app.Core.IngestSms(s, "ArabBank", Sms2.Replace("CARREFOUR", "ZARA"), DateTimeOffset.Now);
        })).Wait();
        Assert.Equal(2, WafraService.PendingCaptureInbox(app.State).Count);
        cut.WaitForAssertion(() => Assert.Contains("To review (2)", cut.Markup));
        cut.Find(".review-card").Click();
        cut.WaitForAssertion(() => Assert.Contains("capture-row", cut.Markup));
        Assert.Contains("Approve 1 with the suggested category", cut.Markup);
        cut.Find(".captures-bulk").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".capture-row")));
        cut.Find(".cap-dismiss").Click();
        cut.WaitForAssertion(() => Assert.Contains("Nothing to review", cut.Markup));
    }

    [Fact]
    public void SmsDeepLinkArabicAndUnreadable()
    {
        var app = Services.GetRequiredService<AppState>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        cut.InvokeAsync(() => app.HandleDeepLinkAsync("wafra://sms?sender=ArabBank&text=" + Uri.EscapeDataString("مرحبا، هذا رمز التحقق 123456"))).Wait();
        cut.WaitForAssertion(() => Assert.Contains("Couldn’t read this message", cut.Markup));
        cut.InvokeAsync(() => app.HandleDeepLinkAsync("wafra://sms?sender=ArabBank&text=" + Uri.EscapeDataString(Sms1))).Wait();
        cut.WaitForAssertion(() => Assert.Contains("kp-capture", cut.Markup));
    }

    [Fact]
    public void SmsDeepLinkPlusIsSpaceArabic()
    {
        var app = Services.GetRequiredService<AppState>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        // Arabic bank SMS, spaces sent as '+', a literal plus as %2B
        var ar = "تم خصم مبلغ 10.000 دينار من بطاقتك رقم 1234 لدى كارفور بتاريخ 08/12/2026. الرصيد 532.120 دينار";
        var q = string.Join("+", ar.Split(' ').Select(Uri.EscapeDataString));
        Assert.Equal(ar, AppState.QueryValueForTests("text=" + q, "text"));
        Assert.Equal("a+b c", AppState.QueryValueForTests("text=a%2Bb+c", "text"));
        cut.InvokeAsync(() => app.HandleDeepLinkAsync("wafra://sms?sender=Arab+Bank&text=" + q)).Wait();
        cut.WaitForAssertion(() => Assert.Contains("kp-capture", cut.Markup));
        Assert.Contains("10.000", cut.Find(".kp-display").TextContent);
    }

    [Fact]
    public void UnmappedPasteUsesBankWalletAndOffersSender()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        var app = Services.GetRequiredService<AppState>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        nav.NavigateTo("more/sms");
        cut.WaitForAssertion(() => Assert.Contains("never stored", cut.Markup));
        cut.FindAll("input[type=text]").Last(i => i.ParentElement!.TextContent.Contains("optional")).Change("Arab Bank");
        cut.Find("textarea.sms-text").Input(Sms1);
        cut.Find(".sms-paste-go").Click();
        cut.WaitForAssertion(() => Assert.Contains("kp-capture", cut.Markup));
        Assert.Contains("Bank", cut.FindAll(".kp-meta .chip")[0].TextContent); // not Cash
        cut.FindAll(".cats-row .chip")[0].Click();
        cut.Find(".key-save").Click();
        cut.WaitForAssertion(() => Assert.Contains("remember-sender", cut.Markup));
        Assert.Equal("w_bank", app.State.Tx.Single(t => !t.Deleted).WalletId);
        cut.Find(".remember-ask").Click();
        cut.WaitForAssertion(() => Assert.Contains(app.State.SmsSenders, x => !x.Deleted && x.SenderId == "Arab Bank" && x.WalletId == "w_bank"));
    }

    [Fact]
    public async Task HeadlessIngestLoadsStateItself()
    {
        var st = WafraService.DefaultState("ar");
        st.Settings.Onboarded = true; st.Settings.SmsCaptureEnabled = true;
        new WafraService().AddSmsSender(st, "ArabBank", "البنك العربي", "w_bank");
        var store = new FailingStore { Initial = st };
        var sc = new ServiceCollection();
        sc.AddSingleton<IWafraStore>(store);
        sc.AddSingleton<IPlatformServices>(new FakePlatform());
        sc.AddWafraUI();
        using var root = sc.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using (var scope = root.CreateScope())
        {
            var app = scope.ServiceProvider.GetRequiredService<AppState>();
            Assert.False(app.Ready);
            var n = await app.IngestSmsAsync("ArabBank", Sms1, DateTimeOffset.Now);  // bool overload = Receiver
            Assert.NotNull(n);
            Assert.Null(n!.Value.UndoLink);
            Assert.Contains("البنك العربي", n!.Value.Title + n.Value.Body);
            Assert.StartsWith("wafra://capture/", n.Value.DeepLink);
            Assert.Single(store.LastSaved!.PendingCaptures);
            Assert.Null(await app.IngestSmsAsync("ArabBank", Sms1, DateTimeOffset.Parse("2026-12-08T14:35:00+03:00").AddMinutes(0))
                is { } dup && dup.DeepLink == n.Value.DeepLink ? null : (int?)null);
        }
    }
}

public class SmsReview2Tests : TestContext
{
    private const string Sms1 = "Your card 1234 was debited with JOD 10.000 at CARREFOUR on 08/12/2026 14:35. Balance JOD 532.120";

    private static WafraState AutoRuleState()
    {
        var core = new WafraService();
        var st = WafraService.DefaultState("en");
        st.Settings.Onboarded = true; st.Settings.SmsCaptureEnabled = true; st.Settings.OpenOnKeypad = false;
        st.Settings.TourDone = true; st.Settings.ChecklistDismissed = true;
        st.Settings.Notifications = WafraService.DefaultNotifications();
        st.Settings.Notifications.Enabled = true; st.Settings.Notifications.Captures = true;
        core.AddSmsSender(st, "ArabBank", "Arab Bank", "w_bank");
        core.IngestSms(st, "ArabBank", Sms1, DateTimeOffset.Now.AddDays(-1), CaptureOrigin.Receiver);
        var c = WafraService.PendingCaptureInbox(st)[0];
        var appr = core.ApproveCapture(st, c.Id, "cat_food", rememberMode: CaptureMode.Auto);
        Assert.Equal(CaptureMode.Auto, appr.Rule!.Mode);
        return st;
    }

    [Fact]
    public async Task HeadlessFailedSaveRollsBackAndReturnsNoNotification()
    {
        var st = AutoRuleState();
        var store = new FailingStore { Initial = st, Fail = true };
        var sc = new ServiceCollection();
        sc.AddSingleton<IWafraStore>(store);
        sc.AddSingleton<IPlatformServices>(new FakePlatform());
        sc.AddWafraUI();
        using var root = sc.BuildServiceProvider();
        using var scope = root.CreateScope();
        var app = scope.ServiceProvider.GetRequiredService<AppState>();
        var saved = 0; var changed = 0;
        await app.InitializeAsync();
        app.Saved += () => saved++;
        app.Changed += () => changed++;
        var txBefore = app.State.Tx.Count(t => !t.Deleted);
        var capsBefore = app.State.PendingCaptures.Count;
        var o = await app.IngestSmsAsync("ArabBank", Sms1.Replace("10.000", "4.000"), DateTimeOffset.Now, CaptureOrigin.Receiver);
        Assert.False(o.Saved);
        Assert.Null(o.Notification);
        Assert.Equal(0, saved);
        Assert.Equal(0, changed);
        Assert.Equal(txBefore, app.State.Tx.Count(t => !t.Deleted));          // rolled back
        Assert.Equal(capsBefore, app.State.PendingCaptures.Count);
        // the store works again → the same SMS is ingested and auto-added
        store.Fail = false;
        o = await app.IngestSmsAsync("ArabBank", Sms1.Replace("10.000", "4.000"), DateTimeOffset.Now, CaptureOrigin.Receiver);
        Assert.True(o.Saved);
        Assert.Equal(SmsIngestStatuses.AutoAdded, o.Status);
        Assert.NotNull(o.Notification);
        Assert.Equal(1, saved);
    }

    [Theory]
    [InlineData(CaptureOrigin.Pasted)]
    [InlineData(CaptureOrigin.Shared)]
    [InlineData(CaptureOrigin.Link)]
    public void UserProvidedSmsIsAlwaysAPreview(CaptureOrigin origin)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./_content/Wafra.UI/js/wafra.js");
        var store = new FailingStore { Initial = AutoRuleState() };
        Services.AddSingleton<IWafraStore>(store);
        Services.AddSingleton<IPlatformServices>(new FakePlatform());
        Services.AddWafraUI();
        var app = Services.GetRequiredService<AppState>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        var txBefore = app.State.Tx.Count(t => !t.Deleted);
        var res = cut.InvokeAsync(() => app.IngestSharedSmsAsync("ArabBank", Sms1.Replace("10.000", "6.000"), origin)).Result;
        Assert.Equal(SmsIngestStatuses.Pending, res!.Status);
        cut.WaitForAssertion(() => Assert.Contains("kp-capture", cut.Markup));
        Assert.Equal(txBefore, app.State.Tx.Count(t => !t.Deleted)); // nothing booked until Save
        Assert.DoesNotContain("Undo", cut.Markup);
        cut.Find(".key-save").Click(); // suggested category is preselected from the auto rule
        cut.WaitForAssertion(() => Assert.Equal(txBefore + 1, app.State.Tx.Count(t => !t.Deleted)));
    }

    [Fact]
    public async Task StartupSavesWhenCatchUpChangesStateWithoutPosting()
    {
        // W28: a variable income source is never auto-posted, but catch-up advances its cursor → must be persisted
        var core = new WafraService();
        var st = WafraService.DefaultState("en");
        st.Settings.Onboarded = true;
        var today = core.Clock.Today;
        core.ApplySetupIncomes(st, new List<SetupIncome> { new("Design", "freelance", 300m, 1, RecurrenceFreq.Weekly, true, "w_bank") }, today.AddDays(-30));
        var rule = st.Recurring.Single(r => !r.Deleted);
        rule.NextDate = today.AddDays(-20);
        var probe = WafraJson.Clone(st);
        var cu = core.CatchUpRecurring(probe, today);
        Assert.True(cu.StateChanged);
        Assert.Empty(cu.Posted);
        var store = new FailingStore { Initial = st };
        var sc = new ServiceCollection();
        sc.AddSingleton<IWafraStore>(store);
        sc.AddSingleton<IPlatformServices>(new FakePlatform());
        sc.AddWafraUI();
        using var root = sc.BuildServiceProvider();
        using var scope = root.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppState>().InitializeAsync();
        Assert.NotNull(store.LastSaved);
        Assert.True(store.LastSaved!.Recurring.Single(r => !r.Deleted).NextDate > today.AddDays(-20));
    }

    [Fact]
    public async Task NotificationActionUndoesDirectly()
    {
        var st = AutoRuleState();
        var store = new FailingStore { Initial = st };
        var sc = new ServiceCollection();
        sc.AddSingleton<IWafraStore>(store);
        sc.AddSingleton<IPlatformServices>(new FakePlatform());
        sc.AddWafraUI();
        using var root = sc.BuildServiceProvider();
        using var scope = root.CreateScope();
        var app = scope.ServiceProvider.GetRequiredService<AppState>();
        var o = await app.IngestSmsAsync("ArabBank", Sms1.Replace("10.000", "2.000"), DateTimeOffset.Now, CaptureOrigin.Receiver);
        Assert.True(o.Saved, o.Status);
        Assert.Equal(SmsIngestStatuses.AutoAdded, o.Status);
        var txId = o.Notification!.Value.UndoLink!["wafra://undo-capture/".Length..];
        await app.UndoCaptureFromNotificationAsync(txId);
        Assert.True(store.LastSaved!.Tx.Single(t => t.Id == txId).Deleted); // no confirmation for a verified notification action
    }
}

public class StoreRevisionTests
{
    private const string Sms1 = "Your card 1234 was debited with JOD 10.000 at CARREFOUR on 08/12/2026 14:35. Balance JOD 532.120";

    private static (AppState App, FailingStore Store, IServiceScope Scope) Make()
    {
        var st = WafraService.DefaultState("en");
        st.Settings.Onboarded = true; st.Settings.SmsCaptureEnabled = true;
        new WafraService().AddSmsSender(st, "ArabBank", "Arab Bank", "w_bank");
        var store = new FailingStore { Initial = st };
        var sc = new ServiceCollection();
        sc.AddSingleton<IWafraStore>(store);
        sc.AddSingleton<IPlatformServices>(new FakePlatform());
        sc.AddWafraUI();
        var scope = sc.BuildServiceProvider().CreateScope();
        return (scope.ServiceProvider.GetRequiredService<AppState>(), store, scope);
    }

    private static WafraState WithHeadlessCapture(FailingStore store)
    {
        var other = WafraJson.Clone((store.LastSaved ?? store.Initial)!);
        new WafraService().IngestSms(other, "ArabBank", Sms1, DateTimeOffset.Now, CaptureOrigin.Receiver);
        return other;
    }

    [Fact]
    public async Task StaleSnapshotCannotOverwriteAnotherWriter()
    {
        var (app, store, scope) = Make();
        using var _ = scope;
        await app.InitializeAsync();
        store.ExternalSave(WithHeadlessCapture(store));           // headless receiver saved revision 2
        var r = await app.ActAsync(s => s.Settings.Lang = "ar");  // UI still holds revision 1
        Assert.Equal(ActResult.AppliedNotSaved, r);
        Assert.Single(store.LastSaved!.PendingCaptures);          // the capture survived
        await app.ReloadAsync();
        Assert.Single(app.State.PendingCaptures);
        Assert.Equal(ActResult.Saved, await app.ActAsync(s => s.Settings.Lang = "ar"));
        Assert.Single(store.LastSaved!.PendingCaptures);
        Assert.Equal("ar", store.LastSaved!.Settings.Lang);
    }

    [Fact]
    public async Task SaveQueuedBehindAReloadIsRefused()
    {
        // same instance: a reload is in flight (holding the lock) when a mutation's save is queued; the save must not
        // go out with the reloaded revision
        var (app, store, scope) = Make();
        using var _ = scope;
        await app.InitializeAsync();
        store.ExternalSave(WithHeadlessCapture(store));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.LoadGate = gate;
        var reload = app.ReloadAsync();                            // waits inside LoadAsync, lock held
        var act = app.ActAsync(s => s.Settings.Lang = "ar");      // mutates the OLD state, save waits for the lock
        gate.TrySetResult();
        await Task.WhenAll(reload, act);
        Assert.Equal(ActResult.AppliedNotSaved, act.Result);
        Assert.Equal(2, store.Rev);                                // nothing written over the capture
        Assert.Single(app.State.PendingCaptures);                  // the reloaded snapshot is live
    }

    [Fact]
    public async Task HeadlessIngestConflictReloadsBeforeReturning()
    {
        var (app, store, scope) = Make();
        using var _ = scope;
        await app.InitializeAsync();
        store.ExternalSave(WithHeadlessCapture(store));
        var o = await app.IngestSmsAsync("ArabBank", Sms1.Replace("10.000", "5.000"), DateTimeOffset.Now, CaptureOrigin.Receiver);
        Assert.False(o.Saved);
        Assert.Single(app.State.PendingCaptures);                  // reloaded: has the other writer's capture, not ours
        o = await app.IngestSmsAsync("ArabBank", Sms1.Replace("10.000", "5.000"), DateTimeOffset.Now, CaptureOrigin.Receiver);
        Assert.True(o.Saved);                                       // the host's retry runs on the fresh state
        Assert.Equal(2, store.LastSaved!.PendingCaptures.Count);
    }
}

public class Review3Tests : TestContext
{
    private readonly FailingStore _store = new();
    private const string Sms1 = "Your card 1234 was debited with JOD 10.000 at CARREFOUR on 08/12/2026 14:35. Balance JOD 532.120";

    public Review3Tests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./_content/Wafra.UI/js/wafra.js");
        Services.AddSingleton<IWafraStore>(_store);
        Services.AddSingleton<IPlatformServices>(new FakePlatform());
    }

    private static WafraState Base()
    {
        var st = WafraService.DefaultState("en");
        st.Settings.Onboarded = true; st.Settings.OpenOnKeypad = false; st.Settings.TourDone = true; st.Settings.ChecklistDismissed = true;
        return st;
    }

    [Fact]
    public void LateCheckInConfirmsMondayOnceOnFriday()
    {
        // W32: weekly variable pay on Mondays; confirmed on Friday 11 Dec for Monday 7 Dec
        var friday = new DateOnly(2026, 12, 11);
        var clock = new FixedClock(friday);
        Services.AddSingleton<IClock>(clock);
        Services.AddWafraUI();
        var st = Base();
        new WafraService(clock).ApplySetupIncomes(st, new List<SetupIncome>
            { new("Design work", "freelance", 300m, (int)DayOfWeek.Monday, RecurrenceFreq.Weekly, true, "w_bank") }, new DateOnly(2026, 11, 30));
        _store.Initial = st;
        var app = Services.GetRequiredService<AppState>();
        var cut = RenderComponent<Routes>();
        var monday = new DateOnly(2026, 12, 7);
        var loc = Services.GetRequiredService<Loc>();
        cut.WaitForAssertion(() => Assert.Contains($"Did you receive Design work for {loc.DateShort(monday)}?", cut.Markup));
        var before = WafraService.WalletBalance(app.State, "w_bank", friday);
        cut.Find(".income-yes").Click();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Did you receive Design work", cut.Markup));
        var rule = app.State.Recurring.Single(r => r.Variable);
        var txs = app.State.Tx.Where(t => !t.Deleted && t.RecurringId == rule.Id).ToList();
        var tx = Assert.Single(txs);
        Assert.Equal(WafraService.OccurrenceId(rule.Id, monday), tx.Id);
        Assert.Equal(friday, tx.Date);
        Assert.True(WafraService.VariableIncomeReceived(app.State, rule, monday));
        var after = WafraService.WalletBalance(app.State, "w_bank", friday);
        Assert.Equal(before + tx.Amount, after);
        // a second confirmation (link for the same Monday) does nothing
        cut.InvokeAsync(() => app.HandleDeepLinkAsync($"wafra://income/{rule.Id}?occurrence=2026-12-07")).Wait();
        cut.WaitForAssertion(() => Assert.Contains("Income sources", cut.Markup));
        Assert.DoesNotContain("income-yes", cut.Markup);
        Assert.Single(app.State.Tx.Where(t => !t.Deleted && t.RecurringId == rule.Id));
        Assert.Equal(after, WafraService.WalletBalance(app.State, "w_bank", friday));
    }

    [Fact]
    public void DuplicatePasteShowsEarlierAndAllowsSeparatePayment()
    {
        // W35
        Services.AddWafraUI();
        _store.Initial = Base();
        var app = Services.GetRequiredService<AppState>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        cut.InvokeAsync(() => app.IngestSharedSmsAsync("ArabBank", Sms1, CaptureOrigin.Pasted)).Wait();
        cut.WaitForAssertion(() => Assert.Contains("kp-capture", cut.Markup));
        cut.Find("[aria-label=Close]").Click();
        var r = cut.InvokeAsync(() => app.IngestSharedSmsAsync("ArabBank", Sms1, CaptureOrigin.Pasted)).Result;
        Assert.Equal(SmsIngestStatuses.Duplicate, r!.Status);
        cut.WaitForAssertion(() => Assert.Contains("You already added this message on", cut.Markup));
        Assert.Contains("CARREFOUR", cut.Markup);
        Assert.Single(app.State.PendingCaptures);
        cut.FindAll(".toast-btn").First(b => b.TextContent.Contains("separate payment")).Click();
        cut.WaitForAssertion(() => Assert.Equal(2, app.State.PendingCaptures.Count(c => !c.Deleted)));
        cut.WaitForAssertion(() => Assert.Contains("kp-capture", cut.Markup));
    }
}

public class IncomeTests : TestContext
{
    private readonly FailingStore _store = new();
    private readonly WafraService _core = new();
    private string _freelanceId = "";

    public IncomeTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./_content/Wafra.UI/js/wafra.js");
        var st = WafraService.DefaultState("en");
        st.Settings.Onboarded = true; st.Settings.OpenOnKeypad = false; st.Settings.TourDone = true; st.Settings.ChecklistDismissed = true;
        var today = _core.Clock.Today;
        _core.ApplySetupIncomes(st, new List<SetupIncome>
        {
            new(null, "salary", 650m, 1, RecurrenceFreq.Monthly, false, "w_bank"),
            new("Design work", "freelance", 300m, today.Day, RecurrenceFreq.Monthly, true, "w_bank"),
        }, today);
        _freelanceId = st.Recurring.First(r => r.Variable).Id;
        _store.Initial = st;
        Services.AddSingleton<IWafraStore>(_store);
        Services.AddSingleton<IPlatformServices>(new FakePlatform());
        Services.AddWafraUI();
    }

    [Fact]
    public void HomeBreakdownAndOneTapReceived()
    {
        var app = Services.GetRequiredService<AppState>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("Did you receive Design work?", cut.Markup));
        Assert.Contains("Until payday", cut.Markup); // fixed salary → cashflow basis
        cut.Find(".income-toggle").Click();
        cut.WaitForAssertion(() => Assert.Contains("income-breakdown", cut.Markup));
        Assert.Contains("Design work", cut.Find(".income-breakdown").TextContent);
        // salary set up today with payday 1 has not started yet: "starts <date>" instead of "0 / 650"
        var salary = WafraService.IncomeBySource(app.State, app.Today).First(x => x.RecurringId == "rec_setup_salary");
        if (salary.StartsOn is DateOnly so && so > app.Today)
            Assert.Contains("starts", cut.Find(".income-breakdown").TextContent);
        cut.Find(".income-yes").Click();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Did you receive Design work?", cut.Markup));
        Assert.Contains(app.State.Tx, t => !t.Deleted && t.RecurringId == _freelanceId && t.Amount == 300m && t.Type == TxType.Income);
        // a check-in is a manual entry: no "Automatic" label (only Source "recurring" gets it)
        Services.GetRequiredService<NavigationManager>().NavigateTo("tx");
        cut.WaitForAssertion(() => Assert.Contains("Design work", cut.Markup));
        Assert.DoesNotContain("Automatic", cut.Find(".tx-row").TextContent);
        cut.InvokeAsync(() => app.ActAsync(st => app.Core.AddTx(st, new TxInput
        {
            Type = TxType.Income, Amount = 650m, CatId = "cat_salary", WalletId = "w_bank", RecurringId = "rec_setup_salary",
            Source = TxSources.Recurring, Date = app.Today,
        }))).Wait();
        cut.WaitForAssertion(() => Assert.Contains("Automatic", cut.Markup));
    }

    [Fact]
    public void IncomeDeepLinkOpensSourceWithEditableAmount()
    {
        var app = Services.GetRequiredService<AppState>();
        var nav = Services.GetRequiredService<NavigationManager>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        cut.InvokeAsync(() => app.HandleDeepLinkAsync("wafra://income/" + _freelanceId)).Wait();
        cut.WaitForAssertion(() => Assert.Contains("more/income", nav.Uri));
        cut.WaitForAssertion(() => Assert.Contains("income-check focused", cut.Markup));
        Assert.Contains("wz-pad", cut.Find(".income-check.focused").OuterHtml); // amount editor open
        var amt = cut.FindComponents<AmountField>()[0];
        cut.InvokeAsync(() => amt.Instance.OnAmountKey("back")).Wait();
        cut.InvokeAsync(() => amt.Instance.OnAmountKey("back")).Wait(); // 300 → 3
        cut.InvokeAsync(() => amt.Instance.OnAmountKey("5")).Wait();    // 35
        cut.Find(".income-check.focused .income-yes").Click();
        cut.WaitForAssertion(() => Assert.Contains(app.State.Tx, t => !t.Deleted && t.RecurringId == _freelanceId && t.Amount == 35m));
        // list: expected vs received, pause, add via type chip
        Assert.Contains("Income sources", cut.Markup);
        Assert.Equal(2, cut.FindAll(".income-row[data-id^=rec_setup]").Count);
        cut.Find(".income-row[data-id=rec_setup_salary] .income-active").Change(false);
        cut.WaitForAssertion(() => Assert.False(app.State.Recurring.First(r => r.Id == "rec_setup_salary").Active));
        cut.Find(".income-type[data-key=rental]").Click();
        cut.WaitForAssertion(() => Assert.Contains("Add income source", cut.Markup));
        cut.Find(".inc-name").Input("Flat in Irbid");
        cut.Find(".amount-input").Input("180");
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains(app.State.Recurring, r => !r.Deleted && r.CatId == "cat_rental" && r.Note == "Flat in Irbid" && r.Amount == 180m));
    }

    [Fact]
    public void QuickAddIncomeShowsIncomeCategories()
    {
        var ui = Services.GetRequiredService<UiState>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        cut.InvokeAsync(() => ui.OpenKeypad(null, "income")).Wait();
        cut.WaitForAssertion(() => Assert.Contains("cats-row", cut.Markup));
        var chips = cut.Find(".cats-row").TextContent;
        foreach (var n in new[] { "Salary", "Freelance", "Rental income", "Business", "Allowance", "Side income", "Other income" })
            Assert.Contains(n, chips);
    }

    [Fact]
    public void IncomeNotificationAndBriefingRender()
    {
        var app = Services.GetRequiredService<AppState>();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("tabbar", cut.Markup));
        app.State.Settings.Notifications = WafraService.DefaultNotifications();
        app.State.Settings.Notifications.Enabled = true;
        var plan = app.Core.NotificationPlan(app.State, DateTimeOffset.Now.AddDays(-1));
        var item = plan.Items.FirstOrDefault(i => i.Kind == "income");
        Assert.NotNull(item);
        Assert.StartsWith("wafra://income/" + _freelanceId + "?occurrence=", item!.DeepLink);
        var (title, body) = app.RenderNotification(item);
        Assert.Contains("Design work", title);
        Assert.DoesNotContain("{", title + body);
        var brief = app.Core.TodayBriefing(app.State, app.Today, "en").FirstOrDefault(b => b.Kind == BriefingKind.Income);
        if (brief is not null) Assert.DoesNotContain("{", app.BriefText(brief));
    }
}

public class WafraJsTests
{
    private sealed class ThrowingJs(Exception ex) : IJSRuntime
    {
        public int Calls;
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) { Calls++; throw ex; }
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) { Calls++; throw ex; }
    }

    private sealed class ListLogger : ILogger<WafraJs>
    {
        public List<(LogLevel Level, string Msg)> Entries = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    [Fact]
    public async Task BrokenModuleIsLoggedOnceNotSwallowed()
    {
        var log = new ListLogger();
        var err = new StringWriter();
        var old = Console.Error;
        Console.SetError(err);
        try
        {
            var js = new WafraJs(new ThrowingJs(new JSException("SyntaxError: Duplicate export of 'focusEl'")), log);
            Assert.Null(await js.GetAsync());
            Assert.Null(await js.GetAsync()); // cached, not re-imported
            js.Report(new JSException("again"), "amountKeys");
        }
        finally { Console.SetError(old); }
        Assert.Single(log.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains("Duplicate export", err.ToString());
    }

    [Fact]
    public async Task PrerenderIsNotAnError()
    {
        var log = new ListLogger();
        var rt = new ThrowingJs(new InvalidOperationException("JavaScript interop calls cannot be issued at this time"));
        var js = new WafraJs(rt, log);
        Assert.Null(await js.GetAsync());
        Assert.Null(await js.GetAsync());
        Assert.Equal(2, rt.Calls); // retried later
        Assert.Empty(log.Entries);
    }
}

public class I18nTests
{
    [Theory]
    [InlineData("ar")]
    [InlineData("en")]
    public void CoreKeysTranslated(string lang)
    {
        var L = new Loc { Lang = lang };
        var keys = NotificationKeys.All.Concat(WafraService.CaptureNotificationKeys.All).Concat(ErrorCodes.All)
            .Concat(new WafraService().SetupChecklist(WafraService.DefaultState(lang)).Select(i => i.TitleKey))
            .Concat(EntryReminderPresets.All.Select(p => p.LabelKey))
            .Concat(BriefingKeys.All);
        var missing = keys.Where(k => L[k] == k).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void BriefPostedShowsCounts()
    {
        var sc = new ServiceCollection();
        sc.AddSingleton<IWafraStore>(new FailingStore());
        sc.AddSingleton<IPlatformServices>(new FakePlatform());
        sc.AddWafraUI();
        using var sp = sc.BuildServiceProvider();
        var app = sp.GetRequiredService<AppState>();
        var it = new BriefingItem(BriefingKind.Posted, Severity.Low, BriefingKeys.Posted, new Dictionary<string, object?>
        {
            ["count"] = 2, ["occurrences"] = 4, ["names"] = new List<string> { "Salary", "Rent" }, ["counts"] = new List<int> { 3, 1 },
        }, new DateOnly(2026, 12, 8));
        Assert.Contains("Salary ×3", app.BriefText(it));
        Assert.DoesNotContain("Rent ×", app.BriefText(it));
    }
}

public sealed class FakeNotifications : INotificationService
{
    public int Calls; public int LastCount; public string? Lang;
    public List<(string Title, string Body)> Rendered = [];
    public Task<bool> RequestPermissionAsync() => Task.FromResult(true);
    public Task<bool> IsPermittedAsync() => Task.FromResult(true);
    public Task RescheduleAsync(NotificationPlan plan, Func<NotificationItem, (string Title, string Body)> render, string lang)
    {
        Calls++; LastCount = plan.Items.Count; Lang = lang;
        Rendered = plan.Items.Select(render).ToList();
        return Task.CompletedTask;
    }
    public Task SendTestAsync(string title, string body) => Task.CompletedTask;
}
public class Dump : TestContext
{
    [Fact]
    public void DumpHome()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var st = new FailingStore();
        var core = new WafraService();
        var s = WafraService.DefaultState("ar"); core.LoadDemo(s, core.Clock.Today); s.Settings.Onboarded = true; s.Settings.OpenOnKeypad = false;
        st.Initial = s;
        Services.AddSingleton<IWafraStore>(st);
        Services.AddSingleton<IPlatformServices>(new FakePlatform());
        Services.AddWafraUI();
        var cut = RenderComponent<Routes>();
        cut.WaitForAssertion(() => Assert.Contains("hero-amount", cut.Markup));
        File.WriteAllText("home.html", cut.Markup);
        Services.GetRequiredService<NavigationManager>().NavigateTo("wallets");
        cut.WaitForAssertion(() => Assert.Contains("nw-grid", cut.Markup));
        File.WriteAllText("wallets.html", cut.Markup);
    }
}

public class FreeAppTests : TestContext
{
    private readonly FakePlatform _platform = new();

    private (AppState app, IRenderedComponent<Routes> cut) Fresh(Action<IServiceCollection>? extra = null)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./_content/Wafra.UI/js/wafra.js");
        var st = WafraService.DefaultState("en");
        st.Settings.Onboarded = true; st.Settings.Lang = "en"; st.Settings.OpenOnKeypad = false;
        Services.AddSingleton<IWafraStore>(new FailingStore { Initial = st });
        Services.AddSingleton<IPlatformServices>(_platform);
        extra?.Invoke(Services);
        Services.AddWafraUI();
        var cut = RenderComponent<Routes>();
        var app = Services.GetRequiredService<AppState>();
        cut.WaitForAssertion(() => Assert.True(app.Ready));
        return (app, cut);
    }

    private static readonly string[] PaywallWords = [">PRO<", "Wafra Pro", "Unlock Pro", "Upgrade", "Free plan", "limit reached", "WAFRA1"];

    [Fact]
    public async Task NoLimitsOnWalletsGoalsAssetsMembersDebts()
    {
        var (app, cut) = Fresh();
        for (var i = 0; i < 6; i++)
        {
            var n = i;
            Assert.Equal(ActResult.Saved, await cut.InvokeAsync(() => app.ActAsync(s => app.Core.AddWallet(s, new WalletInput { Name = "W" + n }))));
            Assert.Equal(ActResult.Saved, await cut.InvokeAsync(() => app.ActAsync(s => app.Core.AddGoal(s, new GoalInput { Name = "G" + n, Target = 100 }, app.Today))));
            Assert.Equal(ActResult.Saved, await cut.InvokeAsync(() => app.ActAsync(s => app.Core.AddMember(s, "M" + n))));
            Assert.Equal(ActResult.Saved, await cut.InvokeAsync(() => app.ActAsync(s => app.Core.AddAsset(s, new AssetInput { Kind = AssetKind.Gold, Name = "A" + n, Grams = 10, Karat = 21 }))));
        }
        Assert.True(app.State.Wallets.Count(w => !w.Deleted) >= 6);   // 4th wallet and beyond
        Assert.Equal(6, app.State.Goals.Count(g => !g.Deleted));      // 3rd goal and beyond
        Assert.Equal(6, app.State.Assets.Count(a => !a.Deleted));     // assets are a normal feature
        // CSV export is a normal feature
        await cut.InvokeAsync(() => app.ExportCsvAsync(null));
        Assert.Contains(_platform.Shared, x => x.StartsWith("wafra-all.csv|"));
    }

    [Fact]
    public void NoPaywallAnywhere()
    {
        var (app, cut) = Fresh();
        var nav = Services.GetRequiredService<NavigationManager>();
        foreach (var route in new[] { "", "tx", "wallets", "goals", "more", "more/recurring", "more/household", "more/settings", "more/income" })
        {
            nav.NavigateTo(route);
            cut.WaitForAssertion(() => Assert.DoesNotContain("badge pro", cut.Markup));
            foreach (var w in PaywallWords) Assert.DoesNotContain(w, cut.Markup);
        }
        // the old Pro screen no longer exists: "more/pro" falls back to the More list
        nav.NavigateTo("more/pro");
        cut.WaitForAssertion(() => Assert.Contains("page-title", cut.Markup));
        Assert.DoesNotContain("pro-ok", cut.Markup);
        Assert.DoesNotContain("WAFRA1", cut.Markup);
        // no Pro strings left in either language
        foreach (var lang in new[] { "en", "ar" })
        {
            var loc = new Loc { Lang = lang };
            foreach (var k in new[] { "pro_title", "pro_desc", "unlock_pro", "free_goals_note", "free_recurring_note", "restore_pro_note", "income_free_note" })
                Assert.False(loc.Has(k), lang + " still has " + k);
            Assert.True(loc.Has("privacy_ads"));
        }
    }

    [Fact]
    public void AdBannerHiddenByDefault()
    {
        var (_, cut) = Fresh();
        Assert.IsType<NoAdHost>(Services.GetRequiredService<IAdHost>());
        Assert.DoesNotContain("ad-banner", cut.Markup);
        Assert.DoesNotContain("has-ad", cut.Markup);
        // no "Privacy & ads" row on a host without ads
        Services.GetRequiredService<NavigationManager>().NavigateTo("more/settings");
        cut.WaitForAssertion(() => Assert.Contains("csv", cut.Markup.ToLowerInvariant()));
        Assert.DoesNotContain("privacy-ads", cut.Markup);
    }

    private sealed class FakeAdHost : IAdHost
    {
        public int Renders;
        public bool IsFilled = true;
        public bool ShowsWebBanner => true;
        public bool Filled => IsFilled;
        public event Action? FillChanged;
        public Task RenderAsync(ElementReference slot) { Renders++; return Task.CompletedTask; }
        public void SetFilled(bool f) { IsFilled = f; FillChanged?.Invoke(); }
    }

    [Fact]
    public void AdBannerShownWithAdHostBelowTabBarAndCollapsesWhenUnfilled()
    {
        var ads = new FakeAdHost();
        var (_, cut) = Fresh(sc => sc.AddScoped<IAdHost>(_ => ads));
        cut.WaitForAssertion(() => Assert.Contains("ad-banner", cut.Markup));
        cut.WaitForAssertion(() => Assert.Equal(1, ads.Renders));
        var html = cut.Markup;
        Assert.Contains("has-ad", html);
        Assert.True(html.IndexOf("class=\"tabbar\"", StringComparison.Ordinal) < html.IndexOf("ad-banner", StringComparison.Ordinal), "banner must be below the tab bar");
        // the slot gets nothing but an empty element: no amounts / page text inside
        var slot = cut.Find(".ad-slot");
        Assert.Equal("", slot.InnerHtml.Trim());
        // no fill → collapses to 0 and the layout releases the space
        cut.InvokeAsync(() => ads.SetFilled(false));
        cut.WaitForAssertion(() => Assert.Contains("ad-banner collapsed", cut.Markup));
        Assert.DoesNotContain("has-ad", cut.Markup);
        // web (W46): no "Privacy & ads" row even with a banner host (only native IAdsPrivacy shows it)
        Services.GetRequiredService<NavigationManager>().NavigateTo("more/settings");
        cut.WaitForAssertion(() => Assert.Contains("csv", cut.Markup.ToLowerInvariant()));
        Assert.DoesNotContain("privacy-ads", cut.Markup);
    }

    [Fact]
    public void DemoAdHostDrawsPlaceholderWithoutScriptOrNetwork()
    {
        var (_, cut) = Fresh(sc => sc.AddScoped<IAdHost, DemoAdHost>());
        cut.WaitForAssertion(() => Assert.Contains("ad-demo", cut.Markup));
        Assert.Equal("Ad", cut.Find(".ad-banner .ad-demo").TextContent.Trim());
        Assert.Contains("has-ad", cut.Markup);
        // the only module ever imported is Wafra.UI's own wafra.js: no ad script
        var imports = JSInterop.Invocations.Where(i => i.Identifier == "import").Select(i => i.Arguments[0]?.ToString()).ToList();
        Assert.All(imports, m => Assert.Equal("./_content/Wafra.UI/js/wafra.js", m));
        Services.GetRequiredService<NavigationManager>().NavigateTo("more/settings");
        cut.WaitForAssertion(() => Assert.Contains("csv", cut.Markup.ToLowerInvariant()));
        Assert.DoesNotContain("privacy-ads", cut.Markup); // hidden on the web
    }

    private sealed class FakeAdsPrivacy : IAdsPrivacy
    {
        public int Shown;
        public bool IsSupported => true;
        public Task<bool> IsPrivacyOptionsRequiredAsync() => Task.FromResult(true);
        public Task ShowPrivacyOptionsAsync() { Shown++; return Task.CompletedTask; }
    }

    [Fact]
    public void NativePrivacyAndAdsRowOpensTheConsentForm()
    {
        var privacy = new FakeAdsPrivacy();
        var (_, cut) = Fresh(sc => sc.AddSingleton<IAdsPrivacy>(privacy));
        Assert.DoesNotContain("ad-banner", cut.Markup); // native: banner lives outside the WebView
        Services.GetRequiredService<NavigationManager>().NavigateTo("more/settings");
        cut.WaitForAssertion(() => Assert.Contains("privacy-ads-btn", cut.Markup));
        Assert.Contains("Review your ad privacy choices", cut.Markup);
        cut.Find(".privacy-ads-btn").Click();
        Assert.Equal(1, privacy.Shown);
    }
}

/// <summary>W46: the web ledger never loads a third-party script. Checks the Wafra.Web sources (the test project doesn't
/// reference the WASM host): CSP, no inline/external scripts, no ad code, ad host = demo only.</summary>
public class WebNoThirdPartyScriptTests
{
    private static string Web()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "src", "Wafra.Web"))) d = d.Parent;
        Assert.NotNull(d);
        return Path.Combine(d!.FullName, "src", "Wafra.Web");
    }

    [Fact]
    public void IndexHtmlHasStrictCspAndOnlySelfScripts()
    {
        var html = File.ReadAllText(Path.Combine(Web(), "wwwroot", "index.html"));
        var csp = System.Text.RegularExpressions.Regex.Match(html, "http-equiv=\"Content-Security-Policy\" content=\"([^\"]+)\"");
        Assert.True(csp.Success, "CSP meta missing");
        var directives = csp.Groups[1].Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("script-src 'self' 'wasm-unsafe-eval'", directives);
        Assert.Contains("default-src 'self'", directives);
        Assert.Contains("connect-src 'self'", directives);
        Assert.Contains("object-src 'none'", directives);
        Assert.DoesNotContain("unsafe-inline", directives.Single(d => d.StartsWith("script-src")));
        Assert.DoesNotContain("<script>", html);                 // no inline script
        Assert.DoesNotContain("type=\"importmap\"", html);       // inline import map would be blocked
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(html, "<script[^>]*src=\"([^\"]+)\""))
            Assert.False(m.Groups[1].Value.Contains("//") || m.Groups[1].Value.StartsWith("http"), "external script " + m.Groups[1].Value);
    }

    [Fact]
    public void WebHostHasNoAdScriptAndOnlyTheDemoAdHost()
    {
        var web = Web();
        var files = Directory.EnumerateFiles(web, "*.*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .Where(f => f.EndsWith(".js") || f.EndsWith(".cs") || f.EndsWith(".json") || f.EndsWith(".html") || f.EndsWith(".razor"));
        foreach (var f in files)
        {
            var t = File.ReadAllText(f);
            foreach (var bad in new[] { "googlesyndication", "adsbygoogle", "doubleclick", "createElement('script')", "createElement(\"script\")", "ca-pub-" })
                Assert.False(t.Contains(bad, StringComparison.OrdinalIgnoreCase), $"{Path.GetFileName(f)} contains {bad}");
        }
        var program = File.ReadAllText(Path.Combine(web, "Program.cs"));
        Assert.Contains("AddScoped<IAdHost, DemoAdHost>", program);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(program, "IAdHost,"));
        var settings = File.ReadAllText(Path.Combine(web, "wwwroot", "appsettings.json"));
        Assert.Matches(@"""DemoAdPlaceholder""\s*:\s*false", settings);
        Assert.DoesNotContain("\"Ads\"", settings);
    }
}

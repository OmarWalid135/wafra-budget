using System.ComponentModel;
using ModelContextProtocol.Server;
using Wafra.Core;

namespace Wafra.Mcp;

/// <summary>Read-only MCP resources (JSON snapshots the client can attach as context).</summary>
[McpServerResourceType]
public sealed class WafraResources(LedgerStore ledger)
{
    [McpServerResource(UriTemplate = "wafra://overview", Name = "overview", Title = "Wafra overview (today)", MimeType = "application/json")]
    [Description("Today's briefing, safe-to-spend, net worth, this month's totals and wallet balances (same data as the get_overview tool).")]
    public string Overview() => Wrap(() => new ReadTools(ledger).Overview());

    [McpServerResource(UriTemplate = "wafra://month/{month}", Name = "month", Title = "Wafra month summary", MimeType = "application/json")]
    [Description("Month summary for yyyy-MM: income, expense, net, by category with budgets, daily vs. monthly, by member (same data as month_summary).")]
    public string Month([Description("Month as yyyy-MM.")] string month) => Wrap(() => new ReadTools(ledger).MonthCore(month));

    private static string Wrap(Func<ToolOutput> f)
    {
        try
        {
            var o = f();
            return Output.ToJson(new { summary = o.Summary, data = o.Data }, indented: true);
        }
        catch (DomainException e) { return Output.ToJson(new { error = Texts.Domain(e) }); }
        catch (ToolError e) { return Output.ToJson(new { error = e.Message }); }
    }
}

/// <summary>Bilingual prompt templates. lang: "ar" or "en" (default: the server's --lang, else the ledger language).</summary>
[McpServerPromptType]
public sealed class WafraPrompts(LedgerStore ledger)
{
    private string Lang(string? lang)
    {
        if (lang is "ar" or "en") return lang;
        try { return ledger.Lang(ledger.Load()); } catch (Exception) { return ledger.Options.Lang ?? "ar"; }
    }

    private const string Rules =
        "Rules: use only numbers returned by the Wafra tools (never invent figures); show amounts with the ledger currency and its decimals; " +
        "keep it short and practical; this is household budgeting help, not regulated financial advice.";
    private const string RulesAr =
        "القواعد: استخدم فقط الأرقام التي ترجعها أدوات وفرة (لا تخترع أرقاماً)؛ اعرض المبالغ بعملة الدفتر وخاناتها العشرية؛ " +
        "كن مختصراً وعملياً؛ هذه مساعدة في ميزانية البيت وليست استشارة مالية مرخّصة.";

    [McpServerPrompt(Name = "monthly_review", Title = "Monthly money review / مراجعة الشهر")]
    [Description("A friendly review of one month: where the money went, budgets, unusual spending, goals, and 3 concrete actions for next month.")]
    public string MonthlyReview(
        [Description("Month yyyy-MM (default: current month).")] string? month = null,
        [Description("ar | en")] string? lang = null)
    {
        var m = string.IsNullOrWhiteSpace(month) ? Resolve.Month(null, ledger.Today).ToString("yyyy-MM") : month;
        return Lang(lang) == "ar"
            ? $"راجع لي مصاريف شهر {m} في وفرة. استدعِ month_summary (month={m}) و compare_months (monthB={m}) و spending_insights للفترة نفسها و list_budgets و list_goals. " +
              "ثم اكتب بالعربية: ١) الدخل والمصروف والصافي ونسبة الادخار؛ ٢) أكثر ٣ فئات صرفاً وتغيرها عن الشهر السابق؛ ٣) الميزانيات المتجاوزة أو القريبة؛ " +
              "٤) المصاريف غير المعتادة؛ ٥) وضع الأهداف؛ ٦) ثلاث خطوات عملية للشهر القادم. " + RulesAr
            : $"Review my Wafra spending for {m}. Call month_summary (month={m}), compare_months (monthB={m}), spending_insights for that month, list_budgets and list_goals. " +
              "Then write: 1) income, expense, net and savings rate; 2) top 3 categories and their change vs. the previous month; 3) budgets over or near the limit; " +
              "4) unusual expenses; 5) goal status; 6) three concrete actions for next month. " + Rules;
    }

    [McpServerPrompt(Name = "can_i_afford", Title = "Can I afford it? / هل أقدر أشتريه؟")]
    [Description("Checks whether a purchase fits the household budget by a date, and proposes a saving plan if not.")]
    public string CanIAfford(
        [Description("What to buy, e.g. \"laptop\" / \"لابتوب\".")] string item,
        [Description("Price in the ledger currency, e.g. \"600\".")] string price,
        [Description("Target date yyyy-MM-dd or a month like \"February\" (optional).")] string? byDate = null,
        [Description("ar | en")] string? lang = null)
    {
        var when = string.IsNullOrWhiteSpace(byDate) ? null : byDate;
        return Lang(lang) == "ar"
            ? $"هل أقدر أشتري {item} بسعر {price}{(when is null ? "" : $" قبل {when}")}؟ استدعِ get_overview و list_wallets و list_recurring و list_goals و list_debts و compare_months. " +
              "احسب: الرصيد المتاح (بعد الفواتير القادمة والديون المستحقة)، متوسط الفائض الشهري (الدخل − المصروف لآخر شهرين)، وعدد الأشهر حتى التاريخ المطلوب. " +
              "أعطني جواباً واضحاً (نعم / نعم بشرط / ليس بعد) مع السبب بالأرقام، وإن لم يكن ممكناً الآن اقترح مبلغاً شهرياً للادخار وهدفاً في وفرة (لا تنشئ شيئاً بدون موافقتي). " + RulesAr
            : $"Can I afford {item} for {price}{(when is null ? "" : $" by {when}")}? Call get_overview, list_wallets, list_recurring, list_goals, list_debts and compare_months. " +
              "Work out: money available now (after upcoming bills and debts due), the average monthly surplus (income − expense over the last two months), and the months left until the date. " +
              "Give a clear verdict (yes / yes-if / not yet) with the numbers behind it; if not yet, suggest a monthly saving amount and a Wafra goal (do not create anything without my confirmation). " + Rules;
    }

    [McpServerPrompt(Name = "savings_plan", Title = "Savings plan / خطة ادخار")]
    [Description("Builds a realistic monthly savings plan from the actual spending, recurring bills and goals.")]
    public string SavingsPlan(
        [Description("Optional target amount to save.")] string? target = null,
        [Description("Optional number of months.")] string? months = null,
        [Description("ar | en")] string? lang = null)
    {
        var goal = string.IsNullOrWhiteSpace(target) ? "" : (string.IsNullOrWhiteSpace(months) ? target : $"{target} / {months}");
        return Lang(lang) == "ar"
            ? $"ساعدني أعمل خطة ادخار{(goal.Length > 0 ? $" (الهدف: {goal} شهر)" : "")}. استدعِ month_summary للشهر الماضي والحالي و spending_insights و list_recurring و list_goals و list_budgets. " +
              "حدّد: الالتزامات الثابتة، المصاريف المرنة التي يمكن تقليلها (مع مبالغ محددة لكل فئة)، المبلغ الشهري الواقعي للادخار، وكيف يتوزع على الأهداف الحالية. " +
              "اقترح ميزانيات للفئات (يمكنني اعتمادها لاحقاً عبر set_budget بعد موافقتي). " + RulesAr
            : $"Help me build a savings plan{(goal.Length > 0 ? $" (target: {goal} months)" : "")}. Call month_summary for last and this month, spending_insights, list_recurring, list_goals and list_budgets. " +
              "Identify fixed commitments, flexible spending that can be cut (with specific amounts per category), a realistic monthly saving amount, and how to split it across the current goals. " +
              "Suggest category budgets (which I may apply later with set_budget after I confirm). " + Rules;
    }
}

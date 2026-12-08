using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using ModelContextProtocol.Protocol;
using Wafra.Core;

namespace Wafra.Mcp;

/// <summary>A tool's answer before it becomes an MCP result: a one-line human summary plus camelCase JSON data.</summary>
public sealed record ToolOutput(string Summary, object Data);

public static class Output
{
    /// <summary>camelCase, nulls omitted, dates "yyyy-MM-dd", enums as camelCase strings, Arabic kept readable.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        Converters = { new IsoDateConverter(), new LocalizedTextConverter(), new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static JsonElement ToElement(object data) => JsonSerializer.SerializeToElement(data, Json);
    public static string ToJson(object data, bool indented = false) =>
        JsonSerializer.Serialize(data, indented ? new JsonSerializerOptions(Json) { WriteIndented = true } : Json);

    /// <summary>Success: content = [summary, JSON], structuredContent = the JSON object.</summary>
    public static CallToolResult Ok(ToolOutput o)
    {
        var el = ToElement(o.Data);
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = o.Summary }, new TextContentBlock { Text = el.GetRawText() }],
            StructuredContent = el,
        };
    }

    public static CallToolResult Error(string message) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = message }],
    };

    /// <summary>Runs a tool body; DomainException / ToolError / IO problems become readable MCP error results (never a crash).</summary>
    public static CallToolResult Run(Func<ToolOutput> body)
    {
        try { return Ok(body()); }
        catch (DomainException e) { return Error(Texts.Domain(e)); }
        catch (ToolError e) { return Error(e.Message); }
        catch (IOException e) { return Error("Ledger file error: " + e.Message); }
        catch (UnauthorizedAccessException e) { return Error("Ledger file access denied: " + e.Message); }
        catch (OverflowException) { return Error("[err_amount] The numbers are too large to compute."); }
    }

    /// <summary>Text of an error/success result (first content block), handy for tests.</summary>
    public static string Text(CallToolResult r) => string.Join("\n", r.Content.OfType<TextContentBlock>().Select(t => t.Text));
}

/// <summary>Readable texts (errors in English for the model; summaries in the ledger/--lang language).</summary>
public static class Texts
{
    public static string Domain(DomainException e)
    {
        var msg = e.Code switch
        {
            ErrorCodes.Amount => "Invalid amount. Send a positive number in the ledger currency, at most its decimals (JOD: 3), e.g. \"3.5\", \"٣٫٥\", \"1,250\" or an expression \"2.5+1.25\".",
            ErrorCodes.Expr => "Could not evaluate the amount expression. Allowed: digits, + - × ÷ * /, parentheses.",
            ErrorCodes.Type => "Invalid transaction type (expense | income | transfer).",
            ErrorCodes.Category => "The category does not exist or does not match the type (expense vs income). Call list_categories.",
            ErrorCodes.Date => "Invalid date. Use yyyy-MM-dd.",
            ErrorCodes.NotFound => "Record not found.",
            ErrorCodes.Recurring => "Invalid recurring rule.",
            ErrorCodes.Goal => "Goal not found or archived. Call list_goals.",
            ErrorCodes.WithdrawExceeds => "The withdrawal is larger than what is saved in this goal.",
            ErrorCodes.Wallet => "Wallet not found or invalid (a transfer needs two different wallets). Call list_wallets.",
            ErrorCodes.Member => "Household member not found.",
            ErrorCodes.Debt => "Debt not found, or person/direction missing. Call list_debts.",
            ErrorCodes.Overpay => "The payment is more than the outstanding amount, or the debt is already closed. Call list_debts.",
            ErrorCodes.Asset => "Invalid asset.",
            ErrorCodes.Loan => "Invalid loan.",
            ErrorCodes.ProRequired => "This needs Wafra Pro (the free plan limit is reached: e.g. 3 open debts, 2 goals, 2 wallets). Ask the user to upgrade in the app, or close/delete an old record first.",
            ErrorCodes.ProCode => "Invalid Pro code.",
            ErrorCodes.Backup => "The ledger file is not a valid Wafra backup" + (e.Detail is null ? "." : $" ({e.Detail})."),
            ErrorCodes.Currency => "Currency mismatch: the ledger currency cannot change once it has data.",
            ErrorCodes.NewerVersion => "The ledger was written by a newer Wafra version. Update Wafra.Mcp before using it.",
            ErrorCodes.Reminder => "Invalid reminder.",
            _ => "Wafra rejected the request.",
        };
        return $"[{e.Code}] {msg}";
    }

    public static string Money(decimal amount, string cur) => Wafra.Core.Money.Format(amount, cur) + " " + cur;

    public static string L(string lang, string en, string ar) => lang == "ar" ? ar : en;

    public static string PausedReason(string? code, string lang) => code switch
    {
        null or "" => "",
        ErrorCodes.Wallet => L(lang, "its wallet was deleted or archived", "المحفظة محذوفة أو مؤرشفة"),
        ErrorCodes.Category => L(lang, "its category was deleted", "الفئة محذوفة"),
        ErrorCodes.Goal => L(lang, "its goal was deleted or archived", "الهدف محذوف أو مؤرشف"),
        ErrorCodes.Member => L(lang, "its member was removed", "الفرد محذوف"),
        _ => code,
    };

    /// <summary>Readable text of a Today briefing item (mirrors the app's brief_* strings).</summary>
    public static string Briefing(BriefingItem b, string lang)
    {
        var p = b.Params;
        string S(string k) => p.TryGetValue(k, out var v) ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "" : "";
        var cur = S("currency");
        string M(string k) => p.TryGetValue(k, out var v) && v is decimal d ? Money(d, cur) : S(k);
        int Days() => p.TryGetValue("days", out var v) && v is int i ? i : 0;
        string Date() => p.TryGetValue("date", out var v) && v is DateOnly d ? d.ToIso() : S("date");
        return b.TitleKey switch
        {
            BriefingKeys.Safe => L(lang, $"Safe to spend today: {M("amount")}", $"المبلغ الآمن للصرف اليوم: {M("amount")}"),
            BriefingKeys.BillToday => L(lang, $"Bill due today: {S("name")} {M("amount")}", $"فاتورة مستحقة اليوم: {S("name")} {M("amount")}"),
            BriefingKeys.BillTomorrow => L(lang, $"Bill due tomorrow: {S("name")} {M("amount")}", $"فاتورة مستحقة غداً: {S("name")} {M("amount")}"),
            BriefingKeys.BillSoon => L(lang, $"Bill in {Days()} days ({Date()}): {S("name")} {M("amount")}", $"فاتورة بعد {Days()} أيام ({Date()}): {S("name")} {M("amount")}"),
            BriefingKeys.DebtLentOverdue => L(lang, $"{S("person")} owes you {M("amount")}, overdue by {-Days()} days", $"{S("person")} عليه لك {M("amount")}، متأخر {-Days()} يوم"),
            BriefingKeys.DebtLentDue => L(lang, $"{S("person")} should repay {M("amount")} in {Days()} days", $"{S("person")} يسدد لك {M("amount")} خلال {Days()} أيام"),
            BriefingKeys.DebtBorrowedOverdue => L(lang, $"You owe {S("person")} {M("amount")}, overdue by {-Days()} days", $"عليك لـ{S("person")} {M("amount")}، متأخر {-Days()} يوم"),
            BriefingKeys.DebtBorrowedDue => L(lang, $"You should repay {S("person")} {M("amount")} in {Days()} days", $"تسدد لـ{S("person")} {M("amount")} خلال {Days()} أيام"),
            BriefingKeys.BudgetOver => L(lang, $"{S("name")} budget exceeded: {S("pct")}% ({M("spent")} of {M("budget")})", $"تجاوزت ميزانية {S("name")}: {S("pct")}% ({M("spent")} من {M("budget")})"),
            BriefingKeys.BudgetNear => L(lang, $"{S("name")} budget at {S("pct")}% ({M("spent")} of {M("budget")})", $"ميزانية {S("name")} وصلت {S("pct")}% ({M("spent")} من {M("budget")})"),
            BriefingKeys.GoalBehind => L(lang, $"Goal behind: {S("name")} (saved {M("saved")}, expected {M("expectedByNow")} by now)", $"هدف متأخر: {S("name")} (مدّخر {M("saved")}، المتوقع {M("expectedByNow")})"),
            BriefingKeys.Posted => L(lang, $"{S("occurrences")} recurring item(s) posted automatically", $"تم تسجيل {S("occurrences")} عملية متكررة تلقائياً"),
            BriefingKeys.IncomeCheck => L(lang, $"Did you receive {S("name")} this month? (expected {M("amount")})", $"هل استلمت {S("name")} هذا الشهر؟ (المتوقع {M("amount")})"),
            BriefingKeys.RecurringPaused => L(lang, $"Recurring \"{S("name")}\" is paused: {PausedReason(S("reason"), lang)}", $"العملية المتكررة \"{S("name")}\" متوقفة: {PausedReason(S("reason"), lang)}"),
            _ => b.TitleKey,
        };
    }
}

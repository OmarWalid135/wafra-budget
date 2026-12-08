namespace Wafra.UI.Services;

/// <summary>
/// Hand-written strings that are not (yet) in app/i18n.js: new Core error/briefing keys and Blazor-only UI keys.
/// Kept separate from the generated LocStrings.g.cs so a regeneration never drops them. These take precedence.
/// </summary>
internal static class LocStringsExtra
{
    internal static readonly IReadOnlyDictionary<string, string> En = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Core error / briefing keys (W05, W07, W08)
        ["err_currency"] = "The currency can’t be changed: you already have entries in this currency, or the file uses a different currency. Nothing was changed.",
        ["err_newer_version"] = "This data was saved by a newer version of Wafra. Update the app to open it. Nothing was changed.",
        ["brief_recurring_paused"] = "“{name}” is paused, it couldn’t be posted on {date}: {reason} Fix it, then switch it on again.",
        ["recurring_paused"] = "Paused: couldn’t post automatically. Switch it on again after fixing it",
        // W04
        ["store_conflict"] = "Updated in another tab. Tap Reload to see the latest data.",
        // free tier: 3 wallets / 6 recurring / 2 members / 2 goals / 3 debts / 0 assets
        ["pro_f1"] = "Unlimited wallets, goals, debts and recurring items (free: 3 wallets, 2 goals, 3 debts, 6 recurring)",
        ["pro_f3"] = "Household: more than 2 members",
        ["pro_desc"] = "Unlimited wallets, goals, debts, 3+ members, assets, CSV",
        ["err_retry_stale"] = "Your data changed since then, so that retry was cancelled. Please repeat the action.",
        // W05
        ["currency_locked"] = "The currency is locked because you already have entries. Changing it would relabel your history and change its decimals. To use another currency, export a backup and start fresh.",
        // W09
        ["restore_pro_note"] = "Restoring a backup doesn’t restore Pro: re-enter your Pro code after restoring.",
        ["pro_beta_free"] = "All features are free during the beta.",
        ["pro_beta_note"] = "Enjoy every Pro feature at no cost while Wafra is in beta.",
        ["pro_buy"] = "Unlock Pro",
        ["pro_restore"] = "Restore purchase",
        ["pro_restored"] = "Purchases restored.",
        ["pro_not_available"] = "Purchases aren’t available right now. Please try again later.",
    };

    internal static readonly IReadOnlyDictionary<string, string> Ar = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["err_currency"] = "ما بنقدر نغيّر العملة: عندك حركات مسجّلة بهالعملة، أو الملف بعملة مختلفة. لم يتغير شيء.",
        ["err_newer_version"] = "هالبيانات محفوظة بإصدار أحدث من وفرة. حدّث التطبيق لتفتحها. لم يتغير شيء.",
        ["brief_recurring_paused"] = "«{name}» موقوف، ما قدرنا نسجّله بتاريخ {date}: {reason} صلّحه وشغّله مرة ثانية.",
        ["recurring_paused"] = "موقوف: ما قدرنا نسجّله تلقائياً. شغّله مرة ثانية بعد ما تصلّحه",
        ["store_conflict"] = "انحدّثت البيانات من تبويب ثاني. اضغط «إعادة تحميل» لتشوف آخر نسخة.",
        ["pro_f1"] = "محافظ وأهداف وديون وعناصر متكررة بلا حدود (المجاني: ٣ محافظ، هدفين، ٣ ديون، ٦ متكررة)",
        ["pro_f3"] = "العائلة: أكثر من فردين",
        ["pro_desc"] = "محافظ وأهداف وديون بلا حدود، ٣ أفراد وأكثر، الأصول، CSV",
        ["err_retry_stale"] = "بياناتك تغيّرت من وقتها، فألغينا إعادة المحاولة. كرّر العملية لو سمحت.",
        ["currency_locked"] = "العملة مقفلة لأنه عندك حركات مسجّلة. تغييرها بيغيّر تسمية سجلّك وعدد الخانات العشرية. لتستخدم عملة ثانية، صدّر نسخة احتياطية وابدأ من جديد.",
        ["restore_pro_note"] = "استرجاع النسخة الاحتياطية ما بيرجّع Pro: أدخل رمز Pro مرة ثانية بعد الاسترجاع.",
        ["pro_beta_free"] = "كل الميزات مجانية خلال الفترة التجريبية.",
        ["pro_beta_note"] = "استمتع بكل ميزات Pro مجاناً طول ما وفرة بالنسخة التجريبية.",
        ["pro_buy"] = "فعّل Pro",
        ["pro_restore"] = "استرجاع المشتريات",
        ["pro_restored"] = "تم استرجاع المشتريات.",
        ["pro_not_available"] = "الشراء غير متاح حالياً. جرّب مرة ثانية لاحقاً.",
    };
}

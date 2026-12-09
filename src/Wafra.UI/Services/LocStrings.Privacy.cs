namespace Wafra.UI.Services;

/// <summary>
/// "Your data stays on your device" strings: wizard trust line, the Your privacy screen (More → privacy), the Wallets
/// badge and the More footer. Every sentence must be literally TRUE for the build that shows it (network audit, see
/// docs/PRIVACY.md): host-specific lines are split into *_app (Android/iOS, the builds with the ad banner) and *_web.
/// Keep docs/PRIVACY.md and the store disclosure table (docs/ADS.md) in step with these texts.
/// Looked up first (before LocStringsExtra), so privacy_note here overrides the generated one.
/// </summary>
internal static class LocStringsPrivacy
{
    internal static readonly IReadOnlyDictionary<string, string> En = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["privacy_note"] = "Your money data is kept on this device. No account, and nothing is sent to us.",
        ["privacy_trust"] = "Your money data is kept on this device, not on our servers. No account, no sign-up: we don’t run any server that receives your data.",
        ["privacy_trust_more"] = "How your privacy is protected",
        ["privacy_badge"] = "Stored on this device",
        ["privacy_title"] = "Your privacy",
        ["privacy_desc"] = "What stays on your device, and what doesn’t",
        ["pv_intro"] = "Wafra has no account and no server for your data. Everything you enter is saved in this app’s own storage on this device.",
        ["pv_stays_h"] = "Stays on this device",
        ["pv_stays_1"] = "Every amount, wallet, budget, goal, debt, note and setting you enter.",
        ["pv_stays_2"] = "Bank SMS: the message is read on this device. Only its details (bank, amount, merchant, the card’s last 4 digits, date) are kept. The SMS text itself is never stored or sent.",
        ["pv_stays_3"] = "Wafra’s own code has no analytics, no tracking and no crash reporting.",
        ["pv_you_h"] = "Leaves only when you do it",
        ["pv_you_1"] = "Backup and CSV export: a file you save or send wherever you choose.",
        ["pv_you_2"] = "Household share: a file you send to your partner yourself (for example on WhatsApp). There is no sync server.",
        ["pv_you_3"] = "WhatsApp reminders: the message (name, amount, due date) goes out only when you press Send in WhatsApp.",
        ["pv_you_os_app"] = "Your phone’s own backup (Google or iCloud), if you turned it on, can include Wafra’s data in your account. We can’t see it.",
        ["pv_ads_h"] = "Ads",
        ["pv_ads_app_1"] = "The free app shows one Google AdMob banner. To show and measure ads, Google’s ad SDK receives device information such as the IP address and, depending on your choices, the device advertising ID.",
        ["pv_ads_app_2"] = "It never receives your financial data: no amounts, categories, merchants, notes or SMS.",
        ["pv_ads_app_3"] = "You can change your ad choices any time in More → Settings → Privacy & ads. The web version of Wafra shows no ads.",
        ["pv_ads_web"] = "The web version shows no ads and loads nothing from other websites.",
        ["pv_notif_h"] = "Notifications",
        ["pv_notif_app"] = "Reminders are scheduled on this phone. If your app version includes news announcements, turning notifications on registers a device token and your language with Google Firebase. No financial data is sent.",
        ["pv_notif_web"] = "Reminders run in this browser. Nothing is sent to a server.",
        ["pv_delete_h"] = "Deleting everything",
        ["pv_delete_app"] = "More → Settings → Delete all data erases all of Wafra’s data on this device. Uninstalling the app does the same.",
        ["pv_delete_web"] = "More → Settings → Delete all data erases all of Wafra’s data in this browser. Clearing this site’s data does the same.",
        ["pv_delete_2"] = "There is no account, so there is nothing else to delete. Files you exported or shared stay wherever you put them.",
        ["pv_policy_h"] = "Privacy policy",
        ["pv_policy_show"] = "Read the privacy policy",
        ["pv_policy_hide"] = "Hide the privacy policy",
        ["pv_policy_1"] = "Wafra is a personal budget app for adults (18+). We, the makers of Wafra, receive none of your data: nothing above is sent to us.",
        ["pv_policy_app"] = "Third parties in the phone app: Google AdMob and Google’s consent tool (UMP) for ads, and Google Firebase only for announcements where the app version includes them. Google’s privacy policy covers the data they receive.",
        ["pv_policy_web"] = "The website is static: your browser downloads Wafra’s files like any web page, then runs Wafra entirely in the browser. It uses no third-party services.",
        ["pv_policy_2"] = "If this policy changes, the new version appears here and on the store page. The same text is published as Wafra’s privacy policy.",
    };

    internal static readonly IReadOnlyDictionary<string, string> Ar = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["privacy_note"] = "بياناتك المالية محفوظة على هذا الجهاز. بدون حساب، وما بيوصلنا منها إشي.",
        ["privacy_trust"] = "بياناتك المالية محفوظة على هذا الجهاز، مش على سيرفراتنا. بدون حساب وبدون تسجيل: ما عنّا أي سيرفر بيستقبل بياناتك.",
        ["privacy_trust_more"] = "كيف نحمي خصوصيتك",
        ["privacy_badge"] = "محفوظة على هذا الجهاز",
        ["privacy_title"] = "خصوصيتك",
        ["privacy_desc"] = "شو بيضل على جهازك، وشو لا",
        ["pv_intro"] = "وفرة ما فيها حساب، وما عنّا سيرفر لبياناتك. كل إشي بتدخله بينحفظ بتخزين التطبيق نفسه على هذا الجهاز.",
        ["pv_stays_h"] = "بيضل على هذا الجهاز",
        ["pv_stays_1"] = "كل مبلغ ومحفظة وميزانية وهدف ودين وملاحظة وإعداد بتدخله.",
        ["pv_stays_2"] = "رسائل البنك: الرسالة بتنقرأ على هذا الجهاز. بنحتفظ بتفاصيلها بس (البنك، المبلغ، التاجر، آخر 4 أرقام من البطاقة، التاريخ). نص الرسالة نفسه ما بينحفظ وما بينبعث أبداً.",
        ["pv_stays_3"] = "كود وفرة نفسه ما فيه تحليلات ولا تتبّع ولا تقارير أعطال.",
        ["pv_you_h"] = "بيطلع بس لما إنت تعمل هيك",
        ["pv_you_1"] = "النسخة الاحتياطية وتصدير CSV: ملف إنت بتحفظه أو بتبعثه وين ما بدك.",
        ["pv_you_2"] = "مشاركة البيت: ملف إنت بتبعثه لشريكك بنفسك (مثلاً على واتساب). ما في سيرفر مزامنة.",
        ["pv_you_3"] = "تذكيرات واتساب: الرسالة (الاسم، المبلغ، تاريخ الاستحقاق) بتطلع بس لما تضغط «إرسال» بواتساب.",
        ["pv_you_os_app"] = "النسخ الاحتياطي تبع تلفونك (Google أو iCloud)، إذا مشغّله، ممكن يشمل بيانات وفرة بحسابك إنت. إحنا ما منشوفها.",
        ["pv_ads_h"] = "الإعلانات",
        ["pv_ads_app_1"] = "التطبيق المجاني بيعرض إعلان واحد من Google AdMob. عشان يعرض الإعلانات ويقيسها، أداة إعلانات Google بتستلم معلومات عن الجهاز مثل عنوان IP، وحسب اختياراتك، معرّف الإعلانات تبع الجهاز.",
        ["pv_ads_app_2"] = "وما بتستلم أبداً بياناتك المالية: لا مبالغ ولا فئات ولا تجار ولا ملاحظات ولا رسائل.",
        ["pv_ads_app_3"] = "بتقدر تغيّر اختيارات الإعلانات بأي وقت من المزيد ← الإعدادات ← الخصوصية والإعلانات. نسخة الويب من وفرة ما فيها إعلانات.",
        ["pv_ads_web"] = "نسخة الويب ما فيها إعلانات، وما بتحمّل إشي من مواقع ثانية.",
        ["pv_notif_h"] = "الإشعارات",
        ["pv_notif_app"] = "التذكيرات بتنجدول على هذا التلفون. إذا نسختك من التطبيق فيها إعلانات الأخبار، تشغيل الإشعارات بيسجّل رمز الجهاز ولغتك عند Google Firebase. ما بينبعث أي بيانات مالية.",
        ["pv_notif_web"] = "التذكيرات بتشتغل بهذا المتصفح. ما بينبعث إشي لأي سيرفر.",
        ["pv_delete_h"] = "حذف كل إشي",
        ["pv_delete_app"] = "المزيد ← الإعدادات ← حذف كل البيانات بيمسح كل بيانات وفرة على هذا الجهاز. وحذف التطبيق بيعمل نفس الإشي.",
        ["pv_delete_web"] = "المزيد ← الإعدادات ← حذف كل البيانات بيمسح كل بيانات وفرة بهذا المتصفح. ومسح بيانات هذا الموقع بيعمل نفس الإشي.",
        ["pv_delete_2"] = "ما في حساب، فما في إشي ثاني لتحذفه. الملفات اللي صدّرتها أو شاركتها بتضل وين ما حطيتها.",
        ["pv_policy_h"] = "سياسة الخصوصية",
        ["pv_policy_show"] = "اقرأ سياسة الخصوصية",
        ["pv_policy_hide"] = "اخفِ سياسة الخصوصية",
        ["pv_policy_1"] = "وفرة تطبيق ميزانية شخصية للكبار (18+). إحنا، صانعي وفرة، ما بيوصلنا أي إشي من بياناتك: ولا إشي من اللي فوق بينبعث إلنا.",
        ["pv_policy_app"] = "الأطراف الثالثة بتطبيق التلفون: Google AdMob وأداة الموافقة من Google ‏(UMP) للإعلانات، وGoogle Firebase بس لإعلانات الأخبار إذا نسخة التطبيق فيها هالميزة. سياسة خصوصية Google بتغطي البيانات اللي بتستلمها.",
        ["pv_policy_web"] = "الموقع ثابت: متصفحك بينزّل ملفات وفرة مثل أي صفحة ويب، وبعدها وفرة بتشتغل كلها داخل المتصفح. ما بيستخدم أي خدمات من أطراف ثالثة.",
        ["pv_policy_2"] = "إذا تغيّرت هالسياسة، النسخة الجديدة بتظهر هون وعلى صفحة المتجر. ونفس النص منشور كسياسة خصوصية وفرة.",
    };
}

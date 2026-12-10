namespace Wafra.UI.Services;

/// <summary>
/// "Your data stays on your device" strings: wizard trust line, the Your privacy SUMMARY screen (More → privacy), the
/// Wallets badge and the More footer. Every sentence must be literally TRUE for the build that shows it: host-specific
/// lines are chosen by <see cref="HostPrivacyProfile"/> (W67). The full policy is NOT here: it is the shared bilingual
/// source <c>Wafra.UI/Resources/privacy-policy.{en,ar}.md</c>, rendered in-app and copied verbatim into docs/PRIVACY.md
/// (tested). Keep both and the store table (docs/ADS.md) in step.
/// Looked up first (before LocStringsExtra), so privacy_note here overrides the generated one.
/// </summary>
internal static class LocStringsPrivacy
{
    internal static readonly IReadOnlyDictionary<string, string> En = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["privacy_note"] = "Your money data is kept on this device. No account, and nothing is sent to us.",
        ["privacy_trust"] = "Your money data is kept on this device, not on our servers. No account, no sign-up. If you turn on household sync, only an encrypted copy that nobody but your household can read is stored online.",
        ["privacy_trust_more"] = "How your privacy is protected",
        ["privacy_badge"] = "Stored on this device",
        ["privacy_title"] = "Your privacy",
        ["privacy_desc"] = "What stays on your device, and what doesn’t",
        ["pv_summary"] = "This is a summary. The full privacy policy is at the end of this page.",
        ["pv_intro_app"] = "Wafra has no account and no server that can read your data. Everything you enter is saved in this app’s own storage on this device.",
        ["pv_intro_web"] = "Wafra has no account and no server for your data. Everything you enter is saved in this browser’s storage for this site, on this device.",
        ["pv_stays_h"] = "Stays on this device",
        ["pv_stays_1"] = "Every amount, wallet, budget, goal, debt, note and setting you enter.",
        ["pv_stays_2"] = "Bank SMS: the message is read on this device. Wafra keeps only the details it needs: bank, amount, currency, merchant, the card’s last 4 digits, the balance the bank reports, the transaction reference, the date, and a one-way fingerprint to spot duplicates. Wafra does not save the original SMS text in your data.",
        ["pv_stays_3"] = "Wafra’s own code has no analytics, no tracking and no crash reporting.",
        ["pv_you_h"] = "Leaves only when you do it",
        ["pv_you_1"] = "Backup and CSV export: a file you save or send wherever you choose.",
        ["pv_you_2"] = "Household: a file you send to your partner yourself (for example on WhatsApp), or optional live sync in the Android and iPhone apps. Sync stores only an end-to-end encrypted copy on Google’s cloud. The key is only in your invite link, so neither we nor Google can read it.",
        ["pv_you_3"] = "WhatsApp reminders: opening WhatsApp passes the phone number and the reminder draft (name, amount, due date) to WhatsApp, or to your browser. You choose whether to send it.",
        ["pv_you_os_phone"] = "Your phone’s own backup (Google or iCloud), if you turned it on, can include Wafra’s data in your account. We can’t see it.",
        ["pv_you_os_computer"] = "Your computer’s own backups (for example Time Machine or File History), if you use them, can include Wafra’s data. We can’t see them.",
        ["pv_host_web"] = "Like any website, the site’s host sees ordinary request information when your browser loads Wafra’s files: your IP address, the time and which app files load. Your entries are never part of those requests.",
        ["pv_ads_h"] = "Ads",
        ["pv_ads_app_1"] = "The free app shows one Google AdMob banner. To show and measure ads, Google’s ad SDK receives device information such as the IP address and, depending on your choices, the device advertising ID.",
        ["pv_ads_app_2"] = "It never receives your financial data: no amounts, categories, merchants, notes or SMS.",
        ["pv_ads_app_3"] = "To review the choices available to you, open More → Settings → Privacy & ads. The web version of Wafra shows no ads.",
        ["pv_ads_web"] = "The web version shows no ads and loads nothing from other websites.",
        ["pv_ads_none"] = "This version of Wafra shows no ads.",
        ["pv_notif_h"] = "Notifications",
        ["pv_notif_local"] = "Reminders are scheduled by this device’s system. No server is involved.",
        ["pv_notif_push"] = "This app version also includes news announcements through Google Firebase. When your phone allows notifications and at least one reminder is on, the app registers a device token and your language topic with Firebase. Turning reminders off starts unsubscribing and deleting that token; if you’re offline, this finishes later, once the app runs online again. No financial data is sent.",
        ["pv_notif_web"] = "Reminders run in this browser, only while Wafra is open. Nothing is sent to a server.",
        ["pv_notif_none"] = "This version of Wafra doesn’t send reminders.",
        ["pv_delete_h"] = "Deleting everything",
        ["pv_delete_app"] = "More → Settings → Delete all data erases the data Wafra stored on this device: your ledger, its recovery copies, temporary share files and scheduled reminders. If it’s interrupted, Wafra finishes it the next time it starts. It doesn’t touch files you exported or shared, or your device’s own or cloud backups.",
        ["pv_delete_web"] = "More → Settings → Delete all data erases the data Wafra stored in this browser: your ledger, its recovery copies, unsaved drafts and scheduled reminders. If it’s interrupted, Wafra finishes it the next time it starts. It doesn’t touch files you exported or shared.",
        ["pv_delete_push"] = "If announcements were on, it also removes the Firebase registration (later, if you’re offline).",
        ["pv_delete_uninstall"] = "Uninstalling the app also erases Wafra’s data from this device.",
        ["pv_delete_site"] = "Clearing this site’s data in your browser also erases it.",
        ["pv_delete_2"] = "There is no account, so there is nothing else to delete.",
        ["pv_policy_h"] = "Privacy policy (full text)",
        ["pv_policy_show"] = "Read the full privacy policy",
        ["pv_policy_hide"] = "Hide the privacy policy",
    };

    internal static readonly IReadOnlyDictionary<string, string> Ar = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["privacy_note"] = "بياناتك المالية محفوظة على هذا الجهاز. بدون حساب، وما بيوصلنا منها إشي.",
        ["privacy_trust"] = "بياناتك المالية محفوظة على هذا الجهاز، مش على سيرفراتنا. بدون حساب وبدون تسجيل. إذا شغّلت مزامنة البيت، بتنحفظ أونلاين بس نسخة مشفّرة ما حدا بيقدر يقراها غير أهل البيت.",
        ["privacy_trust_more"] = "كيف نحمي خصوصيتك",
        ["privacy_badge"] = "محفوظة على هذا الجهاز",
        ["privacy_title"] = "خصوصيتك",
        ["privacy_desc"] = "شو بيضل على جهازك، وشو لا",
        ["pv_summary"] = "هذا ملخّص. سياسة الخصوصية الكاملة بآخر هالصفحة.",
        ["pv_intro_app"] = "وفرة ما فيها حساب، وما في سيرفر بيقدر يقرأ بياناتك. كل إشي بتدخله بينحفظ بتخزين التطبيق نفسه على هذا الجهاز.",
        ["pv_intro_web"] = "وفرة ما فيها حساب، وما عنّا سيرفر لبياناتك. كل إشي بتدخله بينحفظ بتخزين هذا المتصفح لهالموقع، على هذا الجهاز.",
        ["pv_stays_h"] = "بيضل على هذا الجهاز",
        ["pv_stays_1"] = "كل مبلغ ومحفظة وميزانية وهدف ودين وملاحظة وإعداد بتدخله.",
        ["pv_stays_2"] = "رسائل البنك: الرسالة بتنقرأ على هذا الجهاز. وفرة بتحتفظ بس بالتفاصيل اللي بتلزمها: البنك، المبلغ، العملة، التاجر، آخر 4 أرقام من البطاقة، الرصيد اللي بيذكره البنك، رقم مرجع الحركة، التاريخ، وبصمة باتجاه واحد لكشف التكرار. وفرة ما بتحفظ نص الرسالة الأصلي ضمن بياناتك.",
        ["pv_stays_3"] = "كود وفرة نفسه ما فيه تحليلات ولا تتبّع ولا تقارير أعطال.",
        ["pv_you_h"] = "بيطلع بس لما إنت تعمل هيك",
        ["pv_you_1"] = "النسخة الاحتياطية وتصدير CSV: ملف إنت بتحفظه أو بتبعثه وين ما بدك.",
        ["pv_you_2"] = "مشاركة البيت: ملف إنت بتبعثه لشريكك بنفسك (مثلاً على واتساب)، أو مزامنة مباشرة اختيارية بتطبيقات أندرويد والآيفون. المزامنة بتخزن بس نسخة مشفّرة من طرف لطرف على سحابة Google. المفتاح موجود بس برابط الدعوة، فلا إحنا ولا Google بنقدر نقراها.",
        ["pv_you_3"] = "تذكيرات واتساب: فتح واتساب بيعطي رقم التلفون ومسودة التذكير (الاسم، المبلغ، تاريخ الاستحقاق) لواتساب، أو لمتصفحك. إنت بتقرر إذا بدك تبعثها.",
        ["pv_you_os_phone"] = "النسخ الاحتياطي تبع تلفونك (Google أو iCloud)، إذا مشغّله، ممكن يشمل بيانات وفرة بحسابك إنت. إحنا ما منشوفها.",
        ["pv_you_os_computer"] = "النسخ الاحتياطي تبع كمبيوترك (مثل Time Machine أو File History)، إذا بتستخدمه، ممكن يشمل بيانات وفرة. إحنا ما منشوفها.",
        ["pv_host_web"] = "مثل أي موقع، الاستضافة بتشوف معلومات الطلب العادية لما متصفحك يحمّل ملفات وفرة: عنوان IP، الوقت، وأي ملفات من التطبيق انحمّلت. إدخالاتك ما بتكون أبداً جزء من هالطلبات.",
        ["pv_ads_h"] = "الإعلانات",
        ["pv_ads_app_1"] = "التطبيق المجاني بيعرض إعلان واحد من Google AdMob. عشان يعرض الإعلانات ويقيسها، أداة إعلانات Google بتستلم معلومات عن الجهاز مثل عنوان IP، وحسب اختياراتك، معرّف الإعلانات تبع الجهاز.",
        ["pv_ads_app_2"] = "وما بتستلم أبداً بياناتك المالية: لا مبالغ ولا فئات ولا تجار ولا ملاحظات ولا رسائل.",
        ["pv_ads_app_3"] = "لتراجع الاختيارات المتاحة إلك، افتح المزيد ← الإعدادات ← الخصوصية والإعلانات. نسخة الويب من وفرة ما فيها إعلانات.",
        ["pv_ads_web"] = "نسخة الويب ما فيها إعلانات، وما بتحمّل إشي من مواقع ثانية.",
        ["pv_ads_none"] = "هالنسخة من وفرة ما فيها إعلانات.",
        ["pv_notif_h"] = "الإشعارات",
        ["pv_notif_local"] = "التذكيرات بيجدولها نظام هذا الجهاز. ما في أي سيرفر بالموضوع.",
        ["pv_notif_push"] = "نسخة التطبيق هاي فيها كمان إعلانات أخبار عن طريق Google Firebase. لما تلفونك يسمح بالإشعارات ويكون في تذكير واحد على الأقل شغّال، التطبيق بيسجّل رمز الجهاز وموضوع لغتك عند Firebase. إطفاء التذكيرات بيبلّش يلغي الاشتراك ويحذف الرمز؛ إذا كنت بدون إنترنت، بيكمل بعدين لما يشتغل التطبيق وهو متصل. ما بينبعث أي بيانات مالية.",
        ["pv_notif_web"] = "التذكيرات بتشتغل بهذا المتصفح، بس وقت ما تكون وفرة مفتوحة. ما بينبعث إشي لأي سيرفر.",
        ["pv_notif_none"] = "هالنسخة من وفرة ما بتبعث تذكيرات.",
        ["pv_delete_h"] = "حذف كل إشي",
        ["pv_delete_app"] = "المزيد ← الإعدادات ← حذف كل البيانات بيمسح البيانات اللي خزّنتها وفرة على هذا الجهاز: سجلّك، ونسخ الاسترجاع تبعه، وملفات المشاركة المؤقتة، والتذكيرات المجدولة. إذا انقطع الحذف، وفرة بتكمّله أول ما تشتغل المرة الجاية. وما بيلمس الملفات اللي صدّرتها أو شاركتها، ولا النسخ الاحتياطي تبع جهازك أو السحابة.",
        ["pv_delete_web"] = "المزيد ← الإعدادات ← حذف كل البيانات بيمسح البيانات اللي خزّنتها وفرة بهذا المتصفح: سجلّك، ونسخ الاسترجاع تبعه، والمسودات غير المحفوظة، والتذكيرات المجدولة. إذا انقطع الحذف، وفرة بتكمّله أول ما تشتغل المرة الجاية. وما بيلمس الملفات اللي صدّرتها أو شاركتها.",
        ["pv_delete_push"] = "إذا كانت إعلانات الأخبار شغّالة، كمان بيشيل التسجيل عند Firebase (بعدين، إذا كنت بدون إنترنت).",
        ["pv_delete_uninstall"] = "وحذف التطبيق كمان بيمسح بيانات وفرة من هذا الجهاز.",
        ["pv_delete_site"] = "ومسح بيانات هالموقع من متصفحك كمان بيمسحها.",
        ["pv_delete_2"] = "ما في حساب، فما في إشي ثاني لتحذفه.",
        ["pv_policy_h"] = "سياسة الخصوصية (النص الكامل)",
        ["pv_policy_show"] = "اقرأ سياسة الخصوصية كاملة",
        ["pv_policy_hide"] = "اخفِ سياسة الخصوصية",
    };
}

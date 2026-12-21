using System.Text.RegularExpressions;
using Locara.Core;

namespace Locara.Desktop;

internal static partial class StudioStrings
{
    // Core diagnostics are protocol values in several recovery and retry paths.
    // Localize only their presentation, after credential redaction.
    internal static string Error(Exception error) => Diagnostic(ProviderErrorSanitizer.SanitizeUserFacing(error));

    private static readonly (string Prefix, string Suffix, string Format)[] TrialMessages =
    [
        ("جارٍ استعادة ملفات ", " الأصلية", "Restoring the original files for {0}"),
        ("Locara يتابع استعادة تجربة ", " السابقة", "Resuming recovery of the previous trial for {0}"),
        ("استُعيدت ملفات ", " الأصلية بعد التجربة السابقة.", "Restored the original files for {0} after the previous trial."),
        ("تحتاج تجربة ", " إلى مراجعة", "Review the trial for {0}"),
        ("التجربة قيد التشغيل. أغلق ", " لاستعادة الملفات الأصلية.", "Trial running. Close {0} to restore the original files."),
        ("جارٍ تشغيل ", " عبر Steam", "Launching {0} via Steam"),
        ("جارٍ بناء حزمة التجربة", "", "Building the trial package"),
        ("جارٍ حفظ الأصل وتطبيق حزمة التجربة على ", "", "Backing up and applying the trial package to {0}"),
        ("جارٍ حفظ الأصل وتطبيق حزمة التجربة", "", "Backing up and applying the trial package")
    ];

    internal static string Diagnostic(string text)
    {
        text = ProviderErrorSanitizer.LocalizeDiagnostic(text, English);
        if (!English || !text.Any(c => c is >= 'ء' and <= 'ي')) return text;
        if (text == "تجاوز السطر حدّ سياق النموذج. استخدم نموذجاً بسياق أكبر أو ترجمه يدوياً دون اقتطاعه.")
            return "This line exceeds the model context. Choose a larger context or translate it manually without truncating it.";
        if (text == "تعذّر الحصول على رد صالح بعد إعادة المحاولة. راجع السطر أو أعد محاولة الناقص فقط.")
            return "No valid response after retries. Review the line or retry missing lines only.";
        if (text.Contains('\n')) return string.Join('\n', text.Split('\n').Select(Diagnostic));
        if (text.StartsWith("تم حقن التعريب في فتحة لغة «", StringComparison.Ordinal))
            return "Select the replacement language in the game to display Arabic. The original English files are unchanged.";
        if (text.StartsWith("فتحة اللغة المحفوظة «", StringComparison.Ordinal))
            return "The saved language is unavailable. This build uses the original language.";
        if (text.StartsWith("تم استثناء ", StringComparison.Ordinal) && text.Contains("لحماية الملفات الأصلية"))
            return "Shared or unmapped files were skipped to protect the originals. Review the list before sharing.";
        if (text.StartsWith("تجاوز حجم استجابة المزوّد", StringComparison.Ordinal))
            return "The provider response exceeded 8 MiB. Try a smaller batch.";
        if (text == "تغيّرت ملفات التعريب القديمة. راجع القائمة مجددًا قبل المتابعة.")
            return "The previous patches changed. Review them again before continuing.";
        if (text == "يلزم فحص مصدر Unreal الحالي لتعديل طريقة عرض النصوص.")
            return "Scan the current Unreal source before editing text display settings.";
        if (text == "تغيّرت النصوص النشطة. حدّث المجموعة وحاول مجددًا.")
            return "The active lines changed. Reopen the text groups and try again.";
        // Progress messages carry a game name, which belongs to the project and stays unchanged.
        foreach (var (prefix, suffix, format) in TrialMessages)
            if (text.Length >= prefix.Length + suffix.Length && text.StartsWith(prefix, StringComparison.Ordinal)
                && text.EndsWith(suffix, StringComparison.Ordinal))
                return string.Format(format, text[prefix.Length..^suffix.Length]);
        if (text.StartsWith("Enter an API key", StringComparison.Ordinal) || text.StartsWith("Check the saved connection", StringComparison.Ordinal))
            return text;
        if (text.StartsWith("انتهت مهلة انتظار استجابة الخادم", StringComparison.Ordinal))
        {
            var seconds = Regex.Match(text, @"\((\d+) ثانية\)");
            return seconds.Success ? $"The provider timed out after {seconds.Groups[1].Value} seconds."
                : "The provider timed out. Check the timeout and server availability.";
        }
        if (text.StartsWith("التحديث التلقائي معطّل")) return "Automatic updates are disabled in development folders.";
        if (text.StartsWith("توجد نسخة استعادة")) return "A previous update backup is present. Verify recovery before updating.";
        if (text.StartsWith("لا يملك التطبيق")) return "The installation folder is not writable.";
        if (text.StartsWith("لا يمكن تنفيذ التحديث")) return "Automatic updates require an installation path without links.";
        if (text.StartsWith("مسار مجلد") || text.StartsWith("مجلد التثبيت") || text.StartsWith("لم يتم العثور على ملف التشغيل"))
            return "Check the installation folder and executable before updating.";
        if (text.StartsWith("الوجهة السابقة: ", StringComparison.Ordinal)) return "Previous destination: " + text["الوجهة السابقة: ".Length..];
        if (text.StartsWith("المصدر الحالي: ", StringComparison.Ordinal)) return "Current source: " + text["المصدر الحالي: ".Length..];
        if (text.StartsWith("يوجد سجل تثبيت لوجهة أخرى", StringComparison.Ordinal)) return "Restore the previous installation before changing destinations.";
        if (text.StartsWith("وجهة الإيصال تختلف", StringComparison.Ordinal)) return "Receipt destination differs from the confirmed destination.";
        if (text.StartsWith("لم تُستخرج حوارات من قوالب", StringComparison.Ordinal))
            return "No Ren’Py dialogue found. Generate Arabic templates with the matching SDK and scan game/tl/arabic.";
        if (text.StartsWith("استُبعد تلقائياً كملف مختلط", StringComparison.Ordinal))
            return "Auto-excluded as a mixed file. Inspect the sample in the Files tab to include human text manually or analyze it with AI Scout.";
        if (text.StartsWith("استُبعد تلقائياً كملف تقني", StringComparison.Ordinal))
            return "Auto-excluded as a technical/code file. You can include it manually in the Files tab if needed.";
        if (text.StartsWith("ملف لغة أخرى", StringComparison.Ordinal) && text.Contains("استُبعد تلقائياً"))
            return "Auto-excluded as another language file. You can include it manually in the Files tab if needed.";
        if (text.StartsWith("ملف بيانات/إعدادات جانبي", StringComparison.Ordinal) && text.Contains("استُبعد تلقائياً"))
            return "Auto-excluded as a secondary data/config file because dedicated localization files exist. You can include it manually in the Files tab if needed.";
        if (text.Contains("HTTP ", StringComparison.Ordinal))
        {
            var match = Regex.Match(text, @"HTTP \d{3}(?: · [a-z0-9-]+)?");
            if (!match.Success) return "The provider returned an invalid HTTP response.";
            string operation = text.StartsWith("تعذّر جلب النماذج", StringComparison.Ordinal)
                ? "Cannot fetch models" : "Provider request failed";
            string reason = match.Value[..8] switch
            {
                "HTTP 401" => "Verify the API key.",
                "HTTP 403" => "Verify account permissions.",
                "HTTP 404" => "Verify the model and endpoint.",
                "HTTP 402" or "HTTP 429" when text.Contains("الفوترة") => "Check quota and billing.",
                "HTTP 402" => "Check quota and billing.",
                "HTTP 429" => "Rate limited. Retry after cooldown.",
                "HTTP 503" or "HTTP 529" => "Service temporarily unavailable.",
                _ => "Check the endpoint and request settings."
            };
            var retry = Regex.Match(text, @"Retry-After: \d+s");
            return $"{operation} ({match.Value}). {reason}" + (retry.Success ? " " + retry.Value : "");
        }
        if (System.IO.Path.IsPathFullyQualified(text)) return text;
        foreach (var (source, translation) in DiagnosticLabels)
            if (text.StartsWith(source, StringComparison.Ordinal))
                return translation + text[source.Length..];

        if (text.StartsWith("ملف الاتصال «", StringComparison.Ordinal))
            return $"Check the saved connection for {text.Split('«', '»')[1]}. Team roles require a valid non-Azure profile.";
        if (text.Contains("حزمة الوكيل") || text.Contains("فهرس الوكيل") || text.Contains("ملف ردّ") || text.Contains("بصمة الدفعة"))
            return "Invalid Agent Pack. Check manifest.json, batch hashes, reply filenames and IDs. Export again if the source changed.";
        if (text.Contains("ميزانية") || text.Contains("سقف") || text.Contains("الطلبات"))
            return "Check character and request limits before resuming.";
        if (text.Contains("شهادة") || text.Contains("البصمة"))
            return "Cannot verify the certificate or fingerprint. Check the trusted value for this endpoint.";
        if (text.Contains("الخادم") || text.Contains("المزوّد"))
            return "Provider connection failed. Check the server address, network and credentials.";
        if (text.Contains("الرموز") || text.Contains("رمز"))
            return "Check missing or changed placeholders against the original.";
        if (text.Contains("الاستعادة") || text.Contains("الاحتياطية") || text.Contains("التثبيت"))
            return "Verify the recorded installation destination and backup before proceeding.";
        if (text.Contains("نص مترجم")) return text.Replace("نص مترجم", "translated lines");
        if (text.Contains("تغيّر")) return "Source or translation changed. Refresh and review before applying.";
        if (text.Contains("JSON") || text.Contains("الرد") || text.Contains("استجابة"))
            return "Invalid reply. Verify the JSON format, IDs and placeholders.";
        if (text.Contains("المعجم")) return "Review glossary entries and required terms.";
        if (text.Contains("AES")) return "Cannot open the encrypted package. Check the Unreal AES key.";
        if (text.Contains("الفحص") || text.Contains("المصدر")) return "Check the selected source and rescan its files.";
        if (text.Contains("ملف") || text.Contains("المجلد")) return "Check the file format, folder, permissions and whether the file is in use.";
        return "Review the operation details before retrying.";
    }

    private static readonly (string Arabic, string English)[] DiagnosticLabels =
    [
        ("لم نجد سطرًا آمنًا للاختبار. اختر مورد لغة يحتوي على نصوص قابلة للاستبدال.", "No safe sample found. Select a language resource with replaceable lines."),
        ("تُطبّق إعدادات المجموعات المخصّصة على الموارد المطابقة.", "Custom display rules apply to matching resources."),
        ("تغيّر المصدر. أعد فتح التشخيص.", "The source changed. Reopen diagnostics."),
        ("تغيّرت النصوص. أعد فتح التشخيص.", "The text changed. Reopen diagnostics."),
        ("تعذّر بناء عينة التشخيص لهذا المصدر.", "Could not build a diagnostic sample for this source."),
        ("غيّرت قاعدة العرض وسوم التنسيق. اختر الترتيب المنطقي.", "The display rule changed markup. Choose logical order."),
        ("اختر مجلداً جديداً لتصدير حزمة الوكيل.", "Choose a new folder for the Agent Pack."),
        ("تغيّر ترتيب وسوم النص المنسّق.", "Rich text tags are out of order."),
        ("تغيّرت أسماء الرموز المحمية أو عددها.", "Protected token names or counts changed."),
        ("سطر يدوي إضافي داخل نص منسّق.", "Manual line break added to rich text."),
        ("مشفرة • كلمة مرور الجلسة مطلوبة للقراءة", "Encrypted · enter the session password to read"),
        ("يمكن قراءة الفهرس وإعادة البناء", "Index readable · rebuild supported"),
        ("موقوف مؤقتاً", "Paused"),
        ("أعاد الخادم استجابة JSON غير صالحة.", "The server returned invalid JSON."),
        ("انقطع اتصال طلب المزوّد قبل اكتماله.", "The provider disconnected before completing the request."),
        ("أعاد الخادم قائمة نماذج بتنسيق غير متوقع.", "The server returned an unexpected model list format."),
        ("أدخل بصمة SHA-256 لشهادة الخادم، وهي 64 خانة سداسية عشرية.", "Enter the 64 hexadecimal digits of the server certificate SHA-256 fingerprint."),
        ("بصمة الشهادة متاحة لاتصال OpenAI-compatible عبر HTTPS.", "Use an OpenAI-compatible HTTPS connection to pin a certificate."),
        ("اختر نموذج الترجمة.", "Choose a translation model."),
        ("أدخل عنوان API صالحاً مع HTTPS أو خادماً محلياً مع HTTP.", "Use an HTTPS API endpoint or a loopback HTTP address."),
        ("أدخل بيانات الاعتماد في حقل المفتاح فقط.", "Enter credentials only in the key field."),
        ("لا توجد مسودات للمراجعة في النطاق المحدد.", "No drafts to review in this scope."),
        ("لا توجد نصوص معلّقة في نطاق الفريق.", "No pending lines in the team scope."),
        ("لا توجد نصوص في الدفعة الحالية.", "No lines in this batch."),
        ("الصق ردّ النموذج (JSON) أولاً.", "Paste the model reply (JSON) first."),
        ("تغيّر الفحص أو نطاق الترجمة، حدّث الدفعة قبل الحفظ.", "The scan or scope changed. Refresh this batch before saving."),
        ("حزمة الوكيل تخص مصدراً آخر.", "This Agent Pack belongs to a different source."),
        ("تعذّر الوصول إلى خادم المزوّد (فشل حل اسم النطاق DNS).", "Cannot resolve the provider hostname (DNS)."),
        ("تعذّر التحقق من اتصال HTTPS مع خادم المزوّد.", "Cannot verify the provider HTTPS connection."),
        ("أعاد الخادم استجابة JSON غير صالحة.", "The server returned invalid JSON."),
        ("أُلغي الطلب.", "Request cancelled."),
        ("تغيّرت وجهة الاستعادة بعد التأكيد.", "Restore destination changed after confirmation."),
        ("الوجهة المسجلة:", "Recorded destination"),
        ("استعد الأصل قبل أي تثبيت جديد.", "Restore the originals before another installation."),
        ("لم تكتمل عملية التثبيت أو الاستعادة.", "Installation or restoration is incomplete."),
        ("الملف قيد الاستخدام من برنامج آخر أو من اللعبة. أغلق اللعبة وأي نافذة تستخدم الملف ثم أعد المحاولة — ", "File in use. Close the game or other program and retry — "),
        ("تغيّر الملف بعد التثبيت. راجع نسختك الحالية قبل الاستعادة — ", "File changed after installation. Review the current copy before restoring — "),
        ("النسخ الاحتياطية: ", "Backups · "),
        ("مجلد اللعبة المصدر غير موجود: ", "Source game folder missing · "),
        ("يتطلب تجهيز العرض العربي Windows 10 إصدار 1903 أو أحدث مع توفر مكتبة النظام icu.dll.", "Arabic display preparation requires Windows 10 version 1903 or later with the system icu.dll library.")
    ];

    internal static string Stage(string value) => !English ? value : value switch
    {
        "متوقف" => "Stopped", "انتهى" => "Finished", "مكتمل" => "Complete", "جاهز" => "Ready",
        "تحليل العالم" => "World analysis", "ترجمة" => "Translating", "مراجعة" => "Reviewing",
        "تصحيح" => "Correcting", "تدقيق" => "Verifying", "ذاكرة" => "Memory",
        "تحويل احتياطي" => "Switching to alternate provider", "إعادة محاولة" => "Retrying", TranslationTeam.ScoutFallbackStage => "Fallback",
        _ => value
    };
}

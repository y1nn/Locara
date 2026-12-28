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
        if (text.StartsWith("يحتوي المجلد على حزم ثنائية مخصّصة (", StringComparison.Ordinal))
        {
            int start = text.IndexOf('(');
            int end = text.IndexOf(')', start + 1);
            string archives = start >= 0 && end > start ? text[(start + 1)..end].Replace("، ", ", ") : "";
            return archives.Length > 0
                ? $"This folder contains proprietary binary archives ({archives}) with no open localization files — the game likely uses a custom engine."
                : "This folder contains proprietary binary archives with no open localization files — the game likely uses a custom engine.";
        }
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
        ("لعبة Godot — يدعم Locara حزم PCK (الإصدار 2 وGodot 4.5+ الإصدار 3) وملفات .translation الثنائية والملفات النصية مع إعادة البناء والتشغيل عبر المحرك المطابق.",
            "Godot game — Locara supports PCK archives (v2 and Godot 4.5+ v3), binary .translation files and text files with rebuild and matching-engine launch."),
        ("لعبة RPG Maker MV/MZ — استخدم مجلد data المعاد بناؤه داخل نسخة من اللعبة المطابقة وجرّب التشغيل (Playtest).",
            "RPG Maker MV/MZ game — use the rebuilt data folder inside a copy of the matching game and run Playtest."),
        ("لعبة Ren’Py — ولّد قوالب العربية عبر Ren’Py SDK المطابق، حرّر مجلد game/tl/arabic، ثم أعد القوالب المترجمة إلى مجلد اللغة نفسه.",
            "Ren’Py game — generate Arabic templates with the matching Ren’Py SDK, edit game/tl/arabic, and copy the translated templates back to that language folder."),
        ("لعبة Unity — يدعم Locara حزم Addressables (.bundle) وI2 Localization وTextAsset داخل resources/sharedassets/data.unity3d مع حقن خط TextMeshPro العربي تلقائياً وخيار تصدير XUnity.AutoTranslator.",
            "Unity game — Locara supports Addressables (.bundle), I2 Localization and TextAsset resources inside resources/sharedassets/data.unity3d with automatic TextMeshPro Arabic fallback font injection and XUnity.AutoTranslator export."),
        ("لعبة Unreal Engine 4/5 — يقرأ Locara نصوص .locres وجداول StringTable (.uasset) مباشرة من حزم .pak أو المجلدات ويولّد حزمة تعديل جاهزة (*_Locara_P.pak) أو يحدّث حزم UE5 IoStore بالتدفق المباشر مع حقن الخط العربي الثنائي.",
            "Unreal Engine 4/5 game — Locara reads .locres and StringTable (.uasset) text directly from .pak archives or folders and generates a patch pak (*_Locara_P.pak) or stream-patches UE5 IoStore packages with bilingual Arabic font injection."),
        ("لعبة GameMaker — يدعم Locara استخراج وإعادة بناء نصوص مقطع STRG مباشرةً داخل data.win / game.unx / game.ios بالإضافة إلى ملفات الترجمة الخارجية (JSON/CSV/INI/PO/TOML/Lua) مع التثبيت الموثّق ببصمة SHA-256 وتجربة Steam.",
            "GameMaker game — Locara extracts and rebuilds STRG text directly inside data.win / game.unx / game.ios as well as external localization files (JSON/CSV/INI/PO/TOML/Lua), with SHA-256 verified installation and Steam trial."),
        ("ملفات Source الخارجية بنية KeyValues 1. اختبر تحميل الترجمة في نسخة من اللعبة.",
            "Loose Source Engine KeyValues 1 files. Test loading the translation in a copy of the game."),
        ("جداول Creation Engine الخارجية بترميز UTF-8. اختبر تحميل الترجمة وخطوطها في نسخة من اللعبة.",
            "Loose UTF-8 Creation Engine string tables. Test loading the translation and fonts in a copy of the game."),
        ("راجع ملف manifest في المخرجات ثم ادمج الموارد المعاد بناؤها وفق مسار تحميل اللغات الموثّق في اللعبة.",
            "Inspect the output manifest, then integrate the rebuilt resources using the game’s documented language loading path."),
        ("يتطلب التشغيل ملف اللغة الإنجليزي للتثبيت المطابق.",
            "Launching requires the English language file for a matching installation."),
        ("تجربة مؤقتة عبر Steam مع استعادة الملفات.",
            "Temporary Steam trial with automatic file restoration."),
        ("عرض عربي كامل لجميع نصوص اللعبة المعتمدة.",
            "Full Arabic rendering for all approved game text."),
        ("تصدير ملف اللغة.", "Export language file."),
        ("لعبة Godot مثبّتة عبر Steam — تجربة مباشرة عبر Steam مع حفظ الأصل واستعادته تلقائياً، أو تثبيت دائم بضغطة زر.",
            "Steam-installed Godot game — launch a direct Steam trial with automatic backup and restore, or install permanently in one click."),
        ("تشغيل الحزمة المستقلة بمحرك Godot المطابق.", "Launch the standalone pack with the matching Godot engine."),
        ("استورد الحزمة من مشروع Godot الذي يحمّلها.", "Import the pack from the Godot project that loads it."),
        ("يدعم Godot 4 العرض العربي واتجاه RTL والخطوط أصلياً بترميز UTF-8 المنطقي.",
            "Godot 4 natively supports Arabic rendering, RTL layout and fonts using logical UTF-8."),
        ("تحرير قوالب العربية وتجربة النسخة عبر SDK المطابق.",
            "Edit Arabic templates and test the copy with the matching Ren’Py SDK."),
        ("ولّد قوالب العربية من الواجهة عبر SDK المطابق.",
            "Generate Arabic templates from the UI using the matching Ren’Py SDK."),
        ("عُثر على موارد مجمّعة. اختر قوالب العربية أو مجلد المصادر.",
            "Compiled resources detected. Choose Arabic templates or the source folder."),
        ("افتح قالب العربية مباشرة أو اختر مجلد مشروع Ren’Py.",
            "Open the Arabic template directly or choose a Ren’Py project folder."),
        ("اختُبر الحوار والخيارات في عينة Ren’Py 8.6.1.",
            "Dialogue and choices were verified in a Ren’Py 8.6.1 fixture."),
        ("أعد ملفات البيانات إلى نسخة اللعبة أو افتحها ضمن مشروع MV أو MZ المطابق.",
            "Copy the rebuilt data files into a copy of the game or open them in the matching MV/MZ project."),
        ("تحقق بنيوي من رسائل الأحداث والخيارات. يعتمد العرض على خطوط اللعبة.",
            "Structural check for event messages and choices. Rendering depends on the game’s fonts."),
        ("لعبة Unity بنظام I2 Localization (داخل data.unity3d / resources.assets) — يقرأ Locara جميع النصوص ويحقن الخط العربي الاحتياطي وتشكيل العربية تلقائياً مع تجربة Steam والتثبيت المباشر.",
            "Unity game with I2 Localization (data.unity3d / resources.assets) — Locara extracts all strings, injects a fallback Arabic font and shapes Arabic automatically, with Steam trial and direct install."),
        ("لعبة Unity Localization (.bundle) — يقرأ Locara جداول النصوص مباشرة ويعيد بناء الحزمة مع مزامنة فهرس Addressables (catalog.bin/catalog.json) وحقن الخط العربي الاحتياطي (TextMeshPro) عند توفره.",
            "Unity Localization (.bundle) game — Locara reads string tables directly, rebuilds the bundle, updates Addressables catalog.bin/catalog.json hashes and injects a TextMeshPro Arabic fallback font when available."),
        ("لعبة Unity بموارد TextAsset مدمجة (داخل resources.assets / sharedassets*.assets / data.unity3d) — يستخرج Locara النصوص المهيّأة (JSON/CSV/XML/INI/YAML/PO/TXT) ويحقن الخط العربي الاحتياطي (TextMeshPro) تلقائياً.",
            "Unity game with embedded TextAsset resources (resources.assets / sharedassets*.assets / data.unity3d) — Locara extracts structured text (JSON/CSV/XML/INI/YAML/PO/TXT) and injects a TextMeshPro Arabic fallback font automatically."),
        ("لعبة Unity بملفات نصية مفتوحة قابلة للترجمة والتثبيت المباشر مع حقن الخط العربي الاحتياطي (TextMeshPro) عند توفره.",
            "Unity game with loose text files ready for translation and direct install, with TextMeshPro Arabic fallback font injection when available."),
        ("لعبة Unity مجمّعة — لم يُعثر على جداول I2 Localization أو Unity Localization (.bundle) أو TextAsset نصي أو ملفات نصية مفتوحة قابلة للقراءة.",
            "Compiled Unity game — no readable I2 Localization, Unity Localization (.bundle), TextAsset or loose text files were found."),
        ("تجهيز عربي تلقائي (تشكيل ICU والتفاف ذكي للأسطر + حقن خطك المختار في TextMeshPro Fallback عند توفره، مع خيار إيقاف التشكيل للألعاب الداعمة لـ RTL أصلياً).",
            "Automatic Arabic display preparation (ICU shaping, tag-safe line wrapping and TextMeshPro fallback font injection when available, with an option to disable pre-shaping for native-RTL games)."),
        ("لعبة Unreal Engine 4/5 — يقرأ Locara نصوص .locres وجداول StringTable (.uasset) مباشرة من حزم .pak ويولّد حزمة تعديل جاهزة (*_Locara_P.pak) أو يحدّث حزم UE5 IoStore مع التثبيت المباشر وتجربة Steam.",
            "Unreal Engine 4/5 game — Locara reads .locres and StringTable (.uasset) text directly from .pak archives and generates a patch pak (*_Locara_P.pak) or updates UE5 IoStore packages with direct install and Steam trial."),
        ("موارد Unreal Engine (.locres / StringTable .uasset) — قراءة وإعادة بناء ثنائية مباشرة مع دعم UTF-16LE للعربية.",
            "Unreal Engine resources (.locres / StringTable .uasset) — direct binary extraction and rebuild with UTF-16LE Arabic support."),
        ("لعبة Unreal بملفات نصية مفتوحة قابلة للترجمة والتثبيت المباشر.",
            "Unreal game with loose text files ready for translation and direct install."),
        ("لعبة Unreal Engine 5 (IoStore .utoc/.ucas) — لم يُعثر على ملفات .locres أو جداول StringTable غير مشفّرة داخل حزم .pak.",
            "Unreal Engine 5 (IoStore .utoc/.ucas) game — no unencrypted .locres or StringTable assets were found inside .pak archives."),
        ("لعبة Unreal Engine مجمّعة — لم يُعثر على ملفات .locres أو StringTable غير مشفّرة داخل حزم .pak (إذا كانت الحزمة مشفّرة بمفتاح AES يمكنك إدخال المفتاح في الخيارات المتقدمة ثم إعادة الفحص).",
            "Compiled Unreal Engine game — no unencrypted .locres or StringTable assets were found inside .pak archives (if the pak is AES-encrypted, enter the key under Advanced source settings and rescan)."),
        ("يدعم Unreal Engine العرض العربي واتجاه RTL أصلياً عبر HarfBuzz/ICU (تُكتب النصوص بترميز UTF-16LE المنطقي دون حاجة لتشكيل مسبق).",
            "Unreal Engine natively supports Arabic rendering and RTL layout via HarfBuzz/ICU (text is written in logical UTF-16LE without requiring pre-shaping)."),
        ("لعبة GameMaker بملفات ترجمة خارجية — يدعم Locara الترجمة والتثبيت الموثّق وتجربة Steam المباشرة.",
            "GameMaker game with external localization files — Locara supports translation, verified installation and direct Steam trial."),
        ("لعبة GameMaker مجمّعة (data.win) — لم يُعثر على ملفات ترجمة خارجية مفتوحة بجانب حزمة data.win.",
            "Compiled GameMaker game (data.win) — no loose external localization files were found beside data.win."),
        ("تُحفظ ملفات الترجمة بترميز UTF-8؛ يعتمد عرض الحروف العربية المتصلة على دعم الخط المستخدم داخل اللعبة.",
            "Localization files are saved in UTF-8; connected Arabic rendering depends on the font used by the game."),
        ("لم يُعثر على ملفات نصية مدعومة في هذا المصدر.",
            "No supported text files were found in this source."),
        ("صدّر الموارد المعاد بناؤها أو ثبّتها مباشرة داخل اللعبة. افتح إعداد الاستخراج لاختيار الحقول أو الأعمدة.",
            "Export the rebuilt resources or install them directly into the game. Open extraction setup to choose fields or columns."),
        ("لعبة Source — يدعم Locara ملفات KeyValues 1 الخارجية (resource/*_<locale>.txt) بجانب gameinfo.txt فقط ولا يفك أرشيفات .vpk تلقائياً؛ استخرج ملفات اللغات أو فعّلها من تبويب «الملفات».",
            "Source game — Locara supports loose KeyValues 1 catalogs (resource/*_<locale>.txt) beside gameinfo.txt and does not unpack .vpk archives automatically; extract language files or include them from the Files tab."),
        ("لعبة Source (KeyValues 1) — يحافظ Locara على بنية ملفات resource/*_<locale>.txt وترتيب الرموز والترميز الأصلي (BOM). اختبر تحميل الترجمة وعرض العربية داخل نسخة من اللعبة.",
            "Source game (KeyValues 1) — Locara preserves resource/*_<locale>.txt structure, token order and original BOM encoding. Test loading the translation and Arabic display in a copy of the game."),
        ("لعبة Creation Engine — يدعم Locara جداول النصوص الخارجية (.strings / .dlstrings / .ilstrings بترميز UTF-8) بجانب ملف .esm/.esp/.esl ولا يفك أرشيفات .bsa/.ba2 تلقائياً؛ استخرج مجلد Strings أولاً ثم أعد الفحص.",
            "Creation Engine game — Locara supports loose UTF-8 string tables (.strings / .dlstrings / .ilstrings) beside .esm/.esp/.esl plugins and does not unpack .bsa/.ba2 archives automatically; extract the Strings folder first and rescan."),
        ("لعبة Creation Engine — يعيد Locara بناء جداول .strings / .dlstrings / .ilstrings بترميز UTF-8 مع الحفاظ على السجلات المشتركة والمحاذاة. اختبر تحميل الترجمة ودعم خط اللعبة للعربية في نسخة مستقلة.",
            "Creation Engine game — Locara rebuilds UTF-8 .strings / .dlstrings / .ilstrings tables while preserving shared records and padding. Test loading the translation and game font support in a separate copy."),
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

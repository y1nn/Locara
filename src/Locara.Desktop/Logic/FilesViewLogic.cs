using Locara.Core;

namespace Locara.Desktop;

internal sealed record ScannedFileSnapshot(
    string Path,
    string Format,
    int TotalUnits,
    int PendingUnits,
    int ApprovedUnits,
    int HumanCount,
    int TechnicalCount,
    FileQualityVerdict Verdict,
    string RawReason,
    IReadOnlyList<string> Samples,
    bool Included,
    int IncludedUnits,
    bool HumanOnlyFilter);

internal sealed record UnrealAesBannerPresentation(
    bool Visible,
    string Title,
    string Detail,
    string ButtonText);

internal sealed record FilesSummaryPresentation(
    string SelectionSummary,
    bool ShowGuardBanner,
    string GuardTitle,
    string GuardTitleBrushKey,
    string GuardDetail,
    string TranslationGuardText,
    string NavTag,
    bool ShowContinueButton,
    bool RefreshHeaderPrimary);

internal sealed record SelectedFilePreviewPresentation(
    string PathText,
    string ReasonText,
    string SamplesText,
    bool ShowHumanOnlyButton);

internal static class FilesViewLogic
{
    internal static string FormatVerdictLabel(FileQualityVerdict verdict, bool english) => verdict switch
    {
        FileQualityVerdict.Translatable => english ? "Translatable" : "قابل للترجمة",
        FileQualityVerdict.Mixed => english ? "Mixed · check sample" : "مختلط — راجع العينة",
        FileQualityVerdict.AuxiliaryData => english ? "Auxiliary data" : "بيانات جانبية",
        FileQualityVerdict.SecondaryLanguage => english ? "Other language" : "لغة إضافية",
        _ => english ? "Technical" : "تقني / برمجي"
    };

    internal static string VerdictBrushKey(FileQualityVerdict verdict) => verdict switch
    {
        FileQualityVerdict.Translatable => "SuccessFg",
        FileQualityVerdict.Mixed => "WarningFg",
        FileQualityVerdict.AuxiliaryData => "TextMuted",
        FileQualityVerdict.SecondaryLanguage => "InfoFg",
        _ => "DangerFg"
    };

    internal static string FormatReason(FileQualityVerdict verdict, int humanCount, int technicalCount, string rawReason, bool english) =>
        english ? $"{FormatVerdictLabel(verdict, english: true)} · {humanCount} human / {technicalCount} technical" : rawReason;

    internal static string FormatUnitsSummary(
        bool included,
        bool humanOnlyFilter,
        int includedUnits,
        int totalUnits,
        int approvedUnits,
        FileQualityVerdict verdict,
        bool english)
    {
        if (!included && totalUnits == 0 && verdict is FileQualityVerdict.SecondaryLanguage or FileQualityVerdict.AuxiliaryData)
            return english ? "Skipped" : "مُتخطّى";
        if (included && humanOnlyFilter && includedUnits < totalUnits)
            return english ? $"{includedUnits:N0}/{totalUnits:N0} (human text)" : $"{includedUnits:N0}/{totalUnits:N0} (بشري)";
        return approvedUnits > 0
            ? $"{totalUnits:N0} ({approvedUnits:N0} {(english ? "approved" : "معتمد")})"
            : $"{totalUnits:N0}";
    }

    internal static string FormatSamplesPreview(IReadOnlyList<string> samples) =>
        samples.Count == 0 ? "—" : string.Join("  ·  ", samples.Take(4));

    internal static bool MatchesFilter(
        bool included,
        FileQualityVerdict verdict,
        string path,
        string format,
        string samplesPreview,
        string verdictTag,
        string query)
    {
        bool verdictOk = verdictTag switch
        {
            "included" => included,
            "translatable" => verdict == FileQualityVerdict.Translatable,
            "mixed" => verdict == FileQualityVerdict.Mixed,
            "auxiliary" => verdict == FileQualityVerdict.AuxiliaryData,
            "secondary" => verdict == FileQualityVerdict.SecondaryLanguage,
            "technical" => verdict == FileQualityVerdict.Technical,
            _ => true
        };
        if (!verdictOk) return false;
        if (query.Length == 0) return true;
        return path.Contains(query, StringComparison.OrdinalIgnoreCase)
            || format.Contains(query, StringComparison.OrdinalIgnoreCase)
            || samplesPreview.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    internal static UnrealAesBannerPresentation BuildUnrealAesBanner(UnrealAesScanNotice notice, bool english)
    {
        if (!notice.HasIssues)
            return new UnrealAesBannerPresentation(false, "", "", "");

        int total = notice.TotalEncryptedPakCount;
        int missing = notice.MissingKeyPakCount;
        int invalid = notice.InvalidKeyPakCount;
        string sampleSuffix = notice.SamplePaths.Count == 0
            ? ""
            : " (" + string.Join(english ? ", " : "، ", notice.SamplePaths)
                + (total > notice.SamplePaths.Count ? "…" : "") + ")";

        string title;
        string detail;
        if (invalid > 0 && missing == 0)
        {
            title = english ? $"Unreal AES key mismatch for {invalid:N0} .pak files" : $"مفتاح Unreal AES غير مطابق لـ {invalid:N0} حزمة (.pak)";
            detail = english
                ? $"Cannot decrypt the package index with this key{sampleSuffix}."
                : $"تعذّر فك فهرس الحزم بالمفتاح المُدخل{sampleSuffix}. تحقق من مفتاح AES-256 (64 حرف Hex بصيغة 0x... أو 44 حرف Base64) ثم أعد «فحص الملفات».";
        }
        else if (missing > 0 && invalid == 0)
        {
            title = english ? $"Game text is in {missing:N0} AES-256 encrypted Unreal packages" : $"نصوص اللعبة داخل {missing:N0} حزمة Unreal (.pak) مشفّرة بمفتاح AES-256";
            detail = english
                ? $"Locara cannot retrieve the key or decrypt these files automatically{sampleSuffix}. If you have the official AES-256 key, enter it under Unreal AES key and rescan."
                : $"لا يستطيع Locara استخراج أو كسر التشفير تلقائياً{sampleSuffix}. إذا كان لديك مفتاح AES-256 الرسمي للعبة فأدخله في حقل «مفتاح Unreal AES» أعلاه ثم اضغط «فحص الملفات».";
        }
        else
        {
            title = english ? $"Cannot read {total:N0} encrypted Unreal packages (AES-256)" : $"تعذّر قراءة {total:N0} حزمة Unreal (.pak) بسبب التشفير (AES-256)";
            detail = english
                ? $"Missing keys for {missing:N0} packages and mismatched keys for {invalid:N0}{sampleSuffix}. Enter the correct Unreal AES key and rescan."
                : $"توجد حزم بدون مفتاح ({missing:N0}) وحزم بمفتاح غير مطابق ({invalid:N0}){sampleSuffix}. أدخل المفتاح الصحيح في حقل «مفتاح Unreal AES» أعلاه ثم أعد «فحص الملفات».";
        }

        string buttonText = invalid > 0
            ? (english ? "Edit AES key" : "تعديل مفتاح AES")
            : (english ? "Enter AES key" : "إدخال مفتاح AES");

        return new UnrealAesBannerPresentation(true, title, detail, buttonText);
    }

    internal static FilesSummaryPresentation BuildFilesSummary(
        IReadOnlyList<ScannedFileSnapshot> files,
        UnrealAesScanNotice aesNotice,
        bool english)
    {
        if (files.Count == 0)
        {
            if (aesNotice.HasIssues)
            {
                return new FilesSummaryPresentation(
                    SelectionSummary: english
                        ? $"Cannot open {aesNotice.TotalEncryptedPakCount:N0} Unreal packages without a matching AES-256 key."
                        : $"تعذّر فتح {aesNotice.TotalEncryptedPakCount:N0} حزمة Unreal (.pak) لعدم توفّر مفتاح AES-256 مطابق.",
                    ShowGuardBanner: false,
                    GuardTitle: "",
                    GuardTitleBrushKey: "WarningFg",
                    GuardDetail: "",
                    TranslationGuardText: english
                        ? $"Warning · {aesNotice.TotalEncryptedPakCount:N0} encrypted Unreal packages. Check the key and rescan."
                        : $"تنبيه: توجد {aesNotice.TotalEncryptedPakCount:N0} حزمة Unreal (.pak) مشفّرة بمفتاح AES-256 وتحتاج مفتاحاً صالحاً قبل الفحص.",
                    NavTag: "!",
                    ShowContinueButton: false,
                    RefreshHeaderPrimary: true);
            }
            return new FilesSummaryPresentation(
                SelectionSummary: english
                    ? "No files scanned. Scan the game files to begin."
                    : "لا توجد ملفات مفحوصة بعد — اضغط «افحص ملفات اللعبة» لاستعراض الملفات ومعاينة نصوصها.",
                ShowGuardBanner: false,
                GuardTitle: "",
                GuardTitleBrushKey: "AccentIndicator",
                GuardDetail: "",
                TranslationGuardText: "",
                NavTag: "",
                ShowContinueButton: false,
                RefreshHeaderPrimary: false);
        }

        int includedFiles = files.Count(f => f.Included);
        int includedUnits = files.Where(f => f.Included).Sum(f => f.IncludedUnits);
        int totalUnits = files.Sum(f => f.TotalUnits);
        int excludedFiles = files.Count - includedFiles;
        int excludedUnits = Math.Max(0, totalUnits - includedUnits);
        int flaggedIncluded = files.Count(f => f.Included && !f.HumanOnlyFilter
            && f.Verdict is FileQualityVerdict.Mixed or FileQualityVerdict.Technical);
        int technicalExcluded = files.Count(f => !f.Included && f.Verdict == FileQualityVerdict.Technical);
        int mixedExcluded = files.Count(f => !f.Included && f.Verdict == FileQualityVerdict.Mixed);
        int auxiliaryExcluded = files.Count(f => !f.Included && f.Verdict == FileQualityVerdict.AuxiliaryData);
        int secondaryExcluded = files.Count(f => !f.Included && f.Verdict == FileQualityVerdict.SecondaryLanguage);
        bool hasPotOnlyWithSiblingPo = files.Any(f => f.Included && f.Format == "po" && ProjectService.IsGettextTemplate(f.Path))
            && !files.Any(f => f.Included && f.Format == "po" && !ProjectService.IsGettextTemplate(f.Path))
            && files.Any(f => !f.Included && f.Format == "po" && !ProjectService.IsGettextTemplate(f.Path));

        string navTag = includedFiles > 0 ? $"{includedFiles}" : "!";
        bool showContinue = includedUnits > 0;

        string includedLineLabel = includedUnits == 1 ? "line" : "lines";
        string excludedFileLabel = excludedFiles == 1 ? "file" : "files";
        string selectionSummary = english
            ? $"{includedFiles:N0} included · {includedUnits:N0} {includedLineLabel} · {excludedFiles:N0} {excludedFileLabel} excluded"
            : excludedFiles == 0 && excludedUnits == 0
                ? $"المفعّل للترجمة: {includedFiles:N0} ملف ({includedUnits:N0} نص)"
                : $"المفعّل للترجمة: {includedFiles:N0} ملف ({includedUnits:N0} نص)  ·  المستبعد: {excludedFiles:N0} ملف ({excludedUnits:N0} نص)";

        if (includedFiles == 0 && excludedFiles > 0)
        {
            if (aesNotice.HasIssues)
            {
                return new FilesSummaryPresentation(
                    selectionSummary, true,
                    GuardTitle: english
                        ? $"Text is in {aesNotice.TotalEncryptedPakCount:N0} encrypted Unreal packages. Supply the official AES key to scan."
                        : $"النصوص داخل حزم Unreal مشفّرة ({aesNotice.TotalEncryptedPakCount:N0} حزمة .pak بمفتاح AES-256) والملفات الظاهرة تقنية فقط",
                    GuardTitleBrushKey: "WarningFg",
                    GuardDetail: english
                        ? $"Excluded {excludedFiles:N0} technical files to conserve credits. Review the samples before enabling them."
                        : $"استُبعد {excludedFiles:N0} ملف تقني لحماية رصيدك؛ لفحص نصوص اللعبة أدخل مفتاح AES في «إعدادات المصدر والاستخراج» أعلاه ثم أعد الفحص.",
                    TranslationGuardText: english
                        ? $"Encrypted .pak files. No human text enabled ({excludedFiles:N0} technical files excluded)."
                        : $"تنبيه: حزم اللعبة (.pak) مشفّرة بمفتاح AES-256 ولا توجد ملفات نصوص بشرية مفعّلة ({excludedFiles:N0} ملف تقني مستبعد).",
                    navTag, showContinue, RefreshHeaderPrimary: true);
            }
            return new FilesSummaryPresentation(
                selectionSummary, true,
                GuardTitle: english
                    ? $"All {excludedFiles:N0} technical or mixed files excluded to protect your budget."
                    : $"استُبعدت جميع الملفات المكتشفة ({excludedFiles:N0} ملف تقني/مختلط) لحماية رصيدك",
                GuardTitleBrushKey: "WarningFg",
                GuardDetail: english
                    ? "Run AI Scout or review the samples before enabling files."
                    : "شغّل «تحليل ذكي (AI Scout)» أو عاين العينات أدناه وفعّل النصوص البشرية فقط.",
                TranslationGuardText: english
                    ? $"No files enabled for translation ({excludedFiles:N0} excluded)."
                    : $"تنبيه: لا توجد ملفات مفعّلة للترجمة حالياً ({excludedFiles:N0} ملف مستبعد).",
                navTag, showContinue, RefreshHeaderPrimary: true);
        }

        if (flaggedIncluded > 0 || technicalExcluded > 0 || mixedExcluded > 0 || auxiliaryExcluded > 0 || secondaryExcluded > 0 || hasPotOnlyWithSiblingPo)
        {
            var parts = new List<string>();
            if (auxiliaryExcluded > 0)
                parts.Add(english ? $"Excluded {auxiliaryExcluded:N0} sidecar files because official translation files exist" : $"استُبعد {auxiliaryExcluded:N0} ملف بيانات جانبي لوجود ملفات ترجمة رسمية");
            if (mixedExcluded > 0)
                parts.Add(english ? $"Excluded {mixedExcluded:N0} mixed files by default for safety" : $"استُبعد {mixedExcluded:N0} ملف مختلط افتراضياً لحماية اللعبة");
            if (technicalExcluded > 0)
                parts.Add(english ? $"Automatically excluded {technicalExcluded:N0} technical files" : $"استُبعد {technicalExcluded:N0} ملف تقني تلقائياً");
            if (secondaryExcluded > 0)
                parts.Add(english ? $"Excluded {secondaryExcluded:N0} additional language files to keep English" : $"استُبعد {secondaryExcluded:N0} ملف لغة إضافية للاكتفاء بالإنجليزية");
            if (flaggedIncluded > 0)
                parts.Add(english ? $"Review {flaggedIncluded:N0} enabled mixed or technical files before translating." : $"يوجد {flaggedIncluded:N0} ملف مفعّل بتصنيف مختلط أو تقني — يُنصح باستخدام «تحليل ذكي (AI Scout)» أو «تفعيل النصوص البشرية فقط»");
            if (hasPotOnlyWithSiblingPo)
                parts.Add(english ? "Gettext uses a .pot template here. Most games load .po files." : "ملاحظة Gettext: النصوص الحالية في قالب (.pot) ومعظم الألعاب تقرأ ملف (.po) عند التثبيت");

            var brief = new List<string>
            {
                english ? $"Enabled files · {includedFiles:N0}/{files.Count:N0} ({includedUnits:N0} lines)" : $"الملفات المفعّلة: {includedFiles:N0}/{files.Count:N0} ({includedUnits:N0} نص)"
            };
            if (flaggedIncluded > 0) brief.Add(english ? $"Warning · {flaggedIncluded:N0} mixed or technical files enabled" : $"تنبيه: {flaggedIncluded:N0} ملف مختلط/تقني مفعّل");
            if (auxiliaryExcluded > 0) brief.Add(english ? $"{auxiliaryExcluded:N0} sidecars excluded" : $"استُبعد {auxiliaryExcluded:N0} بيانات جانبية");
            if (mixedExcluded > 0) brief.Add(english ? $"{mixedExcluded:N0} mixed excluded" : $"استُبعد {mixedExcluded:N0} مختلط");
            if (secondaryExcluded > 0) brief.Add(english ? $"{secondaryExcluded:N0} other languages excluded" : $"استُبعد {secondaryExcluded:N0} لغة إضافية");
            if (technicalExcluded > 0) brief.Add(english ? $"{technicalExcluded:N0} technical excluded" : $"استُبعد {technicalExcluded:N0} تقني");

            return new FilesSummaryPresentation(
                selectionSummary, true,
                GuardTitle: english
                    ? $"Source ready · {includedFiles:N0} files enabled ({includedUnits:N0} lines)"
                    : $"المصدر جاهز للتعريب — {includedFiles:N0} ملف مفعّل ({includedUnits:N0} نص)",
                GuardTitleBrushKey: flaggedIncluded > 0 ? "WarningFg" : "AccentIndicator",
                GuardDetail: string.Join(" · ", parts) + ".",
                TranslationGuardText: string.Join(" · ", brief),
                navTag, showContinue, RefreshHeaderPrimary: true);
        }

        return new FilesSummaryPresentation(
            selectionSummary, true,
            GuardTitle: english
                ? $"Ready · {includedFiles} files · {includedUnits} lines"
                : $"الملفات صافية وجاهزة للتعريب ({includedFiles:N0} ملف · {includedUnits:N0} نص)",
            GuardTitleBrushKey: "SuccessFg",
            GuardDetail: english ? "Choose a translation method or review the samples." : "اختر طريقة الترجمة أو راجع عينات الملفات.",
            TranslationGuardText: english
                ? $"{includedFiles} of {files.Count} files · {includedUnits} lines"
                : $"الملفات المفعّلة للترجمة: {includedFiles:N0} من {files.Count:N0} ({includedUnits:N0} نص).",
            navTag, showContinue, RefreshHeaderPrimary: true);
    }

    internal static SelectedFilePreviewPresentation BuildSelectedFilePreview(ScannedFileSnapshot? file, bool english)
    {
        if (file == null)
        {
            return new SelectedFilePreviewPresentation(
                PathText: english
                    ? "Choose a file to preview up to five lines."
                    : "اختر ملفاً من الجدول أعلاه لمعاينة أول 5 نصوص فيه قبل الترجمة.",
                ReasonText: "",
                SamplesText: "",
                ShowHumanOnlyButton: false);
        }

        string unitsSummary = FormatUnitsSummary(
            file.Included, file.HumanOnlyFilter, file.IncludedUnits, file.TotalUnits, file.ApprovedUnits, file.Verdict, english);
        string verdictLabel = FormatVerdictLabel(file.Verdict, english);
        string reason = FormatReason(file.Verdict, file.HumanCount, file.TechnicalCount, file.RawReason, english);

        string pathText = $"{file.Path}  [{file.Format}]  ·  {unitsSummary} {(english ? "lines" : "نص")}";
        string reasonText = english
            ? $"{verdictLabel} · {file.IncludedUnits} of {file.TotalUnits} included"
            : file.HumanOnlyFilter
                ? $"التصنيف: {verdictLabel} — مُفعّل بوضع «النصوص البشرية فقط» ({file.IncludedUnits:N0} من {file.TotalUnits:N0} نص، مع حماية القيم التقنية)."
                : $"التصنيف: {verdictLabel} — {reason}";

        string samplesText = file.Samples.Count == 0
            ? (file.Verdict == FileQualityVerdict.SecondaryLanguage && !file.Included
                ? (english ? "(Skipped extra language analysis for a faster scan.)" : "(تم تخطي تحليل ملف اللغة الإضافية لتسريع الفحص وتوفير الذاكرة — فعّل الملف من مربع التضمين لاستخراج نصوصه فوراً)")
                : file.Verdict == FileQualityVerdict.AuxiliaryData && !file.Included
                    ? (english ? "(Skipped sidecar analysis for a faster scan.)" : "(تم تخطي تحليل الملف الجانبي لتسريع الفحص لوجود ملفات ترجمة رسمية — فعّل الملف من مربع التضمين لاستخراج نصوصه فوراً)")
                    : (english ? "(No text extracted from this file)" : "(لا توجد نصوص مستخرجة في هذا الملف)"))
            : string.Join('\n', file.Samples.Select((s, i) => $"{i + 1}. {s}"));

        bool canFilterHuman = file.HumanCount > 0 && file.TechnicalCount > 0 && (!file.Included || !file.HumanOnlyFilter);
        return new SelectedFilePreviewPresentation(pathText, reasonText, samplesText, canFilterHuman);
    }
}

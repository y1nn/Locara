using System.Globalization;
using System.IO;
using Locara.Core;

namespace Locara.Desktop;

internal sealed record WorkflowAnalysisPresentation(
    bool ShowPanel,
    string DetectionSummary,
    string AnalysisDetails);

internal sealed record DeliveryGuidePresentation(
    bool NeedsRecovery,
    bool ShowRetryInspection,
    bool ShowPreviewDelivery,
    bool CanDirectInstall,
    bool ShowResolveDelivery,
    string ResolveDeliveryLabel,
    bool ShowDirectInstall,
    bool EmphasizePreview,
    bool EmphasizeDirectInstall,
    bool UseDefaultHintResource,
    string HintText);

internal static class StudioCardFormatting
{
    internal static bool ShouldShowPreRunCostCard(bool simpleMode, string? modelText) =>
        !(simpleMode && string.IsNullOrWhiteSpace(modelText));

    internal static bool ShouldShowCategoryControls(bool simpleMode, ContentCategory selectedCategories) =>
        !(simpleMode && selectedCategories == ContentCategory.All);

    internal static WorkflowAnalysisPresentation FormatWorkflowAnalysis(WorkflowAnalysis info, int existingLineCount, bool english)
    {
        string evidence = info.SpecificEngine
            ? (english ? "Likely engine" : "محرك محتمل")
            : (english ? "Generic detection · verify engine" : "كشف عام · تحقّق من المحرك");
        string locales = info.Locales.Length == 0
            ? (english ? "Language unknown" : "اللغة غير محددة")
            : string.Join(", ", info.Locales.Take(6));
        string summary = $"{evidence} · {info.Engine} · {string.Join(", ", info.Formats.Take(5))} · {locales}";
        if (info.Mixed + info.Diagnostics > 0)
            summary += english
                ? $" · {info.Mixed} mixed, {info.Diagnostics} scan notices"
                : $" · {info.Mixed} مختلط، {info.Diagnostics} ملاحظات فحص";

        string details = english
            ? $"{existingLineCount:N0} translated · {info.Duplicates:N0} duplicates · {info.Protected:N0} with protected tokens"
            : $"{existingLineCount:N0} مترجم · {info.Duplicates:N0} مكرر · {info.Protected:N0} برموز محمية";
        if (info.RepeatedTerms.Length > 0)
            details += (english ? " · Glossary candidates " : " · للمعجم ") + string.Join(" / ", info.RepeatedTerms);
        if (info.Mixed + info.Diagnostics > 0)
            details += english ? " · Check flagged files before starting." : " · راجع الملفات قبل البدء.";

        return new WorkflowAnalysisPresentation(info.Engine.Length > 0, summary, details);
    }

    internal static string FormatRecommendedRoute(
        PreRunCostEstimate estimate,
        TeamSettings settings,
        bool needsModelSetup,
        bool useLocalDefaults,
        int? sequentialEstimateSeconds,
        bool english)
    {
        if (estimate.UnitsToProcess == 0)
            return english
                ? "Memory covers this scope. Review the matches as drafts."
                : "تغطي الذاكرة كل النصوص. راجع النتائج كمسودات.";
        if (needsModelSetup)
            return english
                ? "Start manually or with chat. Complete setup for automatic translation."
                : "ابدأ يدويًا أو بالمحادثة. للترجمة الآلية أكمل إعداد الاتصال.";

        var routes = estimate.Roles.Where(r => r.MaxCalls > 0)
            .Select(r => $"{r.Provider} / {r.Model}").Distinct().ToArray();
        string strategy = settings.ReviewDrafts ? (english ? "Draft review" : "مراجعة المسودات")
            : settings.FastMode ? (english ? "Local checks after translation" : "فحص محلي بعد الترجمة")
            : settings.SmartReview ? (english ? "Smart review with context and glossary" : "مراجعة ذكية مع السياق والمعجم")
            : (english ? "Review every line" : "تدقيق كل سطر");
        string reason = useLocalDefaults
            ? (english ? "Small batches to limit local load" : "دفعات صغيرة لتخفيف الحمل المحلي")
            : (english ? "Using configured routes" : "حسب مسارات المشروع");
        string text = $"{strategy} · {string.Join(" · ", routes)}\n{reason} · "
            + (english ? $"{settings.BatchSize} lines per batch" : $"{settings.BatchSize} سطرًا للدفعة");
        if (sequentialEstimateSeconds is { } seconds)
            text += english ? $" · ~{seconds:N0}s sequentially at sample speed" : $" · نحو {seconds:N0} ث بالتتابع وفق العينة";
        else
            text += english ? " · ETA during run" : " · يتضح الوقت أثناء التشغيل";
        return text;
    }

    internal static DeliveryGuidePresentation BuildDeliveryGuide(
        bool simpleMode,
        InPlaceInstallHealth? deliveryHealth,
        PreBuildQaReport? qaReport,
        bool english)
    {
        bool recovery = DeliveryGuide.NeedsRecovery(deliveryHealth);
        bool guided = simpleMode && deliveryHealth != null && qaReport != null;
        var step = recovery
            ? DeliveryStep.Recovery
            : guided
                ? DeliveryGuide.Next(deliveryHealth!.Value, qaReport!.ApprovedInScope, qaReport.BlockingScanErrors.Count != 0)
                : (DeliveryStep?)null;

        string resolveLabel = step == DeliveryStep.Files
            ? (english ? "Resolve scan errors" : "حل أخطاء الفحص")
            : qaReport is { DraftUnits: 0, TokenErrors.Count: 0 }
                ? (english ? "Translate text" : "ترجمة النصوص")
                : (english ? "Review translations" : "مراجعة الترجمة");

        bool useDefaultHint = !guided && !recovery;
        string hintText = useDefaultHint ? "" : step switch
        {
            DeliveryStep.Recovery => english
                ? "Check the original files and recovery options before reinstalling."
                : "تحقق من حالة النسخة الأصلية قبل أي تثبيت جديد.",
            DeliveryStep.Installed => english
                ? "Keep this project and its backups to restore original files at any time."
                : "احتفظ بالمشروع ونسخه الاحتياطية لاستعادة الملفات متى احتجت إليها.",
            DeliveryStep.Files => english
                ? "Resolve scan errors in Files first."
                : "أصلح مشكلات الفحص في الملفات أولًا.",
            DeliveryStep.Review => english
                ? "Preview drafts now. Approve the lines to install first."
                : "يمكن معاينة المسودات. اعتمد النصوص المطلوبة قبل التثبيت.",
            _ => english
                ? $"Preview the package, then confirm installation. {qaReport!.ApprovedInScope:N0} approved lines are in scope. Locara verifies the backup."
                : $"عاين الحزمة ثم أكّد تثبيت {qaReport!.ApprovedInScope:N0} سطرًا معتمدًا. سيتحقق البرنامج من النسخة الاحتياطية."
        };

        return new DeliveryGuidePresentation(
            NeedsRecovery: recovery,
            ShowRetryInspection: recovery,
            ShowPreviewDelivery: !recovery,
            CanDirectInstall: !recovery && deliveryHealth != null,
            ShowResolveDelivery: step is DeliveryStep.Review or DeliveryStep.Files,
            ResolveDeliveryLabel: resolveLabel,
            ShowDirectInstall: step is not (DeliveryStep.Review or DeliveryStep.Files or DeliveryStep.Recovery),
            EmphasizePreview: step == DeliveryStep.Preview,
            EmphasizeDirectInstall: !guided,
            UseDefaultHintResource: useDefaultHint,
            HintText: hintText);
    }

    internal static string FormatCategoryScopeSummary(
        ContentCategoryCounts counts,
        ContentCategory selected,
        string? translationMode,
        bool english)
    {
        int included = 0;
        if ((selected & ContentCategory.DialogueAndSubtitles) != ContentCategory.None) included += counts.DialogueAndSubtitles;
        if ((selected & ContentCategory.UiAndSettings) != ContentCategory.None) included += counts.UiAndSettings;
        if ((selected & ContentCategory.LoreQuestsAndItems) != ContentCategory.None) included += counts.LoreQuestsAndItems;
        if ((selected & ContentCategory.GeneralOther) != ContentCategory.None) included += counts.GeneralOther;

        if (translationMode == "editor-scope")
            return english ? "Using editor filters" : "نطاق المحرّر يعتمد فلاتر صفحة المحرّر (البحث، الحالة، وفئة المحرّر)";
        if (counts.Total == 0)
            return english ? "Scan for categories" : "افحص اللعبة لعرض توزيع الفئات";
        if (selected == ContentCategory.All)
            return english ? $"All categories ({counts.Total:N0} lines)" : $"جميع الفئات مشمولة ({counts.Total:N0} نص)";
        return english ? $"{included:N0} of {counts.Total:N0} lines" : $"مشمول: {included:N0} من {counts.Total:N0} نص";
    }

    internal static ArabicFontChoice FormatDisplayFont(ArabicFontChoice font, bool english) => english ? font with
    {
        DisplayName = font.IsCustom ? Path.GetFileNameWithoutExtension(font.FilePath) ?? font.DisplayName
            : font.DisplayName.Split(" — ")[0] + (font.Id == ArabicFontCatalog.DefaultFontId ? " (default)" : ""),
        Category = font.IsCustom ? "Custom" : font.ResourceName != null ? "Built-in" : "Windows"
    } : font;

    internal static string FormatFontStatus(FontCompatibility result, bool english) => !english ? result.Summary :
        !result.IsValidFont ? "Invalid TrueType or OpenType font." :
        (result.FullyCompatible ? "Compatible" : "Limited support") + $" · {result.PresentationFormsCount}/141 Arabic forms";

    internal static string FormatCapabilitySummary(SourceCapability capability, bool english, Func<string, string>? diagnosticFormatter = null)
    {
        Func<string, string> diag = diagnosticFormatter ?? StudioStrings.Diagnostic;
        string engine = capability.Engine == "generic" ? (english ? "General files" : "ملفات عامة") : capability.Engine;
        if (capability.Version.Length > 0) engine += " " + capability.Version;
        string readStatus = capability.CanRead
            ? (english ? "Available" : "متاحة")
            : (english ? "Needs a readable source" : "تحتاج مصدراً قابلاً للقراءة");
        string buildStatus = capability.CanBuild
            ? (english ? "Available for scanned lines" : "متاحة للنصوص الممسوحة")
            : (english ? "Scan exportable lines first" : "تحتاج فحصاً بنصوص قابلة للتصدير");
        string trialStatus = capability.Launch != GameLaunch.None
            ? (english ? "Available" : "متاحة")
            : (english ? "See restore instructions below" : "راجع طريقة الإرجاع أدناه");

        string result = english
            ? $"{engine}\nReading · {readStatus}\nRebuild · {buildStatus}\nTrial from Locara · {trialStatus}\n{diag(capability.Deployment)}"
            : $"{engine}\nالقراءة — {readStatus}\nإعادة البناء — {buildStatus}\nالتجربة من Locara — {trialStatus}\n{diag(capability.Deployment)}";
        if (capability.Arabic.Length > 0)
            result += "\n" + diag(capability.Arabic);
        return result;
    }

    internal static string FormatLanguageSlotName(string code, bool english)
    {
        if (code.Length == 0)
            return english ? "Original language (usually English)" : "اللغة الأصلية (الإنجليزية عادةً)";
        if (!english) return TargetLanguageSlotService.FormatSlotDisplayLabel(code);
        try { return CultureInfo.GetCultureInfo(code.Replace('_', '-')).EnglishName + " (" + code + ")"; }
        catch (CultureNotFoundException) { return code; }
    }

    internal static string FormatInstalledLanguageName(string? locale, bool english) => locale == null
        ? (english ? "Unknown (older installation)" : "غير مسجّلة (تثبيت سابق)")
        : FormatLanguageSlotName(locale, english);

    internal static bool IsInstallLanguageChange(string? installedLocale, string selectedLocale) =>
        !string.Equals(installedLocale, selectedLocale, StringComparison.OrdinalIgnoreCase);

    internal static string FormatTargetLanguageSlotHint(TargetLanguageSlot? slot, int totalAvailableSlots, bool english)
    {
        if (slot == null || slot.IsDefault)
        {
            string hint = english
                ? "Arabic replaces the original language. Locara backs up its files for restoration."
                : "يحلّ التعريب محل اللغة الأصلية، ويحفظ Locara ملفاتها للاستعادة.";
            if (totalAvailableSlots == 1)
                hint += english
                    ? "\nLocara found no matching files for other languages in the scanned source."
                    : "\nلم يجد Locara ملفات لغة أخرى مطابقة في المصدر المفحوص.";
            return hint;
        }

        string activeHint = english
            ? $"After installation, select {slot.DisplayLabel} in the game to display Arabic."
            : $"اختر «{slot.DisplayLabel}» داخل اللعبة لعرض التعريب بعد التثبيت.";
        if (slot.TotalActiveResourceCount > 0 && slot.MatchedResourceCount < slot.TotalActiveResourceCount)
        {
            activeHint += english
                ? $"\nCovers {slot.MatchedResourceCount:N0} of {slot.TotalActiveResourceCount:N0} active files. Shared files without a matching language path will be excluded to protect originals."
                : $"\nيغطي {slot.MatchedResourceCount:N0} من {slot.TotalActiveResourceCount:N0} ملفات نشطة — الملفات المشتركة بدون مسار لغة مقابل ستُستثنى تلقائياً لحماية الأصل.";
        }
        return activeHint;
    }

    internal static string FormatDirectInstallNavTag(InPlaceInstallHealth health, bool english) => health switch
    {
        InPlaceInstallHealth.RecoveryRequired or InPlaceInstallHealth.DifferentDestination => english ? "Restore !" : "استعادة !",
        InPlaceInstallHealth.ModifiedExternally => english ? "Update !" : "تحديث !",
        InPlaceInstallHealth.Installed => english ? "Installed ✓" : "مثبّت ✓",
        _ => ""
    };

    internal static string FormatDirectInstallOriginalDetail(string? destination, string? engine, bool english)
    {
        if (string.IsNullOrWhiteSpace(destination))
            return english
                ? "Choose the source game folder to detect the destination."
                : "اختر مجلد اللعبة المصدر أولاً ليتم التعرّف على مسار التثبيت تلقائياً.";
        string engineLabel = string.IsNullOrWhiteSpace(engine)
            ? ""
            : (english ? $" · Engine {engine}" : $" · المحرك: {engine}");
        return english
            ? $"Detected folder · {destination}{engineLabel}"
            : $"المسار المكتشف تلقائياً: {destination}{engineLabel}";
    }
}

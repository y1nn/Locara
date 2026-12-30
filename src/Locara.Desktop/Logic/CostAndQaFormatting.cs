using System.Globalization;
using System.Text;
using Locara.Core;

namespace Locara.Desktop;

internal sealed record PreRunRolePresentation(
    string RoleLabel,
    string ModelSummary,
    string CallsAndTokensSummary,
    string CostSummary,
    string CostBrushKey);

internal sealed record PreRunSavingsPresentation(
    bool ShowTm,
    string TmText,
    bool ShowCache,
    string CacheText)
{
    internal bool ShowPanel => ShowTm || ShowCache;
}

internal sealed record PreRunCostPresentation(
    bool IsEmptyScope,
    bool IsAllSharedTm,
    string ScopeBadge,
    string Headline,
    string HeadlineBrushKey,
    string TokensText,
    bool ShowSetPriceButton,
    PreRunSavingsPresentation Savings,
    IReadOnlyList<PreRunRolePresentation> Roles,
    string FooterNote);

internal sealed record QaBadgePresentation(
    string Text,
    string ForegroundKey,
    string BackgroundKey,
    string BorderKey);

internal sealed record QaCategoryRowPresentation(
    string CountText,
    string ForegroundKey,
    bool CanFix);

internal sealed record QaGatePresentation(
    QaBadgePresentation Badge,
    string SummaryText,
    IReadOnlyList<QaCategoryRowPresentation> Rows,
    string LengthLabelText,
    bool CanFixLengthBot,
    bool ExpandDetails,
    bool ShowLengthChip,
    string LengthChipText);

internal sealed record LengthAuditBannerPresentation(
    string Title,
    string Detail,
    string ShortenOverflowLabel,
    bool ShowShortenOverflow);

internal static class CostAndQaFormatting
{
    internal static PreRunSavingsPresentation BuildSavingsPills(PreRunCostEstimate est, bool english)
    {
        bool showTm = est.SharedTmMatchedUnits > 0;
        string tmText = "";
        if (showTm)
        {
            string usdPart = est.IsAllLocalFree || est.SharedTmSavedMaxUsd <= 0
                ? ""
                : est.SharedTmSavedMaxUsd - est.SharedTmSavedMinUsd >= 0.0001
                    ? $" (~{UsagePricingLogic.FormatUsd(est.SharedTmSavedMinUsd)}–{UsagePricingLogic.FormatUsd(est.SharedTmSavedMaxUsd)})"
                    : $" (~{UsagePricingLogic.FormatUsd(est.SharedTmSavedMaxUsd)})";
            tmText = english
                ? $"Shared memory savings · -{est.SharedTmMatchedUnits:N0} lines{usdPart}"
                : $"توفير الذاكرة المشتركة: -{est.SharedTmMatchedUnits:N0} نص{usdPart}";
        }

        bool showCache = est.AnthropicCacheSavedUsd >= 0.0001;
        string cacheText = showCache
            ? (english
                ? $"Anthropic cache discount · -{UsagePricingLogic.FormatUsd(est.AnthropicCacheSavedUsd)}"
                : $"خصم كاش Anthropic: -{UsagePricingLogic.FormatUsd(est.AnthropicCacheSavedUsd)}")
            : "";

        return new PreRunSavingsPresentation(showTm, tmText, showCache, cacheText);
    }

    internal static PreRunCostPresentation BuildPreRunCostPresentation(PreRunCostEstimate est, bool english)
    {
        if (est.TotalScopeUnits == 0)
        {
            return new PreRunCostPresentation(
                IsEmptyScope: true,
                IsAllSharedTm: false,
                ScopeBadge: english ? "· 0 lines" : "· 0 نص",
                Headline: "$0.00",
                HeadlineBrushKey: "TextMuted",
                TokensText: english ? "No pending lines in the selected scope and categories." : "لا توجد نصوص معلّقة في النطاق والفئات المختارة حالياً.",
                ShowSetPriceButton: false,
                Savings: new PreRunSavingsPresentation(false, "", false, ""),
                Roles: [],
                FooterNote: "");
        }

        var savings = BuildSavingsPills(est, english);
        if (est.UnitsToProcess == 0 && est.SharedTmMatchedUnits > 0)
        {
            return new PreRunCostPresentation(
                IsEmptyScope: false,
                IsAllSharedTm: true,
                ScopeBadge: english ? $"· {est.TotalScopeUnits:N0} lines (all in shared memory)" : $"· {est.TotalScopeUnits:N0} نص (الكل في الذاكرة المشتركة)",
                Headline: "$0.00",
                HeadlineBrushKey: "SuccessFg",
                TokensText: english ? $"Shared memory covers all {est.SharedTmMatchedUnits:N0} lines without using tokens." : $"جميع النصوص ({est.SharedTmMatchedUnits:N0}) ستُعبَّأ من الذاكرة المشتركة دون استهلاك توكنز.",
                ShowSetPriceButton: false,
                Savings: savings,
                Roles: [],
                FooterNote: english ? "Estimated locally. No data or telemetry sent." : "تقدير محلي فوري بدون إرسال أي بيانات أو قياس عن بُعد.");
        }

        string scopeBadge;
        string tokensText;
        if (english)
        {
            scopeBadge = $"· {est.UnitsToProcess:N0} lines · {est.EstimatedBatches:N0} batches · {est.Mode}";
            tokensText = est.IsRange
                ? $"Estimated tokens · {est.MinTotalTokens:N0}–{est.MaxTotalTokens:N0}"
                : $"Estimated tokens · {est.MaxTotalTokens:N0} ({est.MaxInputTokens:N0} in · {est.MaxOutputTokens:N0} out)";
        }
        else
        {
            string modeLabel = est.Mode switch
            {
                "fast" => "سريع",
                "team" => "مراجعة شاملة",
                "review-drafts" => "تدقيق مسودات",
                _ => "ذكي"
            };
            scopeBadge = $"· {est.UnitsToProcess:N0} نص · {est.EstimatedBatches:N0} دفعة · وضع {modeLabel}";
            tokensText = est.IsRange
                ? $"تقدير التوكنز: {est.MinTotalTokens:N0} – {est.MaxTotalTokens:N0} (دخل {est.MinInputTokens:N0}–{est.MaxInputTokens:N0} · خرج {est.MinOutputTokens:N0}–{est.MaxOutputTokens:N0})"
                : $"تقدير التوكنز: ~{est.MaxTotalTokens:N0} (دخل {est.MaxInputTokens:N0} · خرج {est.MaxOutputTokens:N0})";
        }

        string headline;
        string headlineBrushKey;
        if (est.IsAllLocalFree)
        {
            headline = english ? "$0.00 (local)" : "$0.00 (محلي)";
            headlineBrushKey = "SuccessFg";
        }
        else if (est.HasUnknownPrice && est.MaxCostUsd <= 0)
        {
            headline = english ? "Set price" : "حدّد السعر";
            headlineBrushKey = "WarningFg";
        }
        else
        {
            string plus = est.HasUnknownPrice ? "+" : "";
            headline = est.IsRange
                ? $"~{UsagePricingLogic.FormatUsd(est.MinCostUsd)} – {UsagePricingLogic.FormatUsd(est.MaxCostUsd)}{plus}"
                : $"~{UsagePricingLogic.FormatUsd(est.MaxCostUsd)}{plus}";
            headlineBrushKey = est.HasUnknownPrice ? "WarningFg" : "AccentIndicator";
        }

        var roleItems = new List<PreRunRolePresentation>(est.Roles.Count);
        foreach (var r in est.Roles)
        {
            string modelSummary = $"{r.Provider} · {(string.IsNullOrWhiteSpace(r.Model) ? (english ? "(no model)" : "(بدون نموذج)") : r.Model)}";
            long minTok = r.MinInputTokens + r.MinOutputTokens;
            long maxTok = r.MaxInputTokens + r.MaxOutputTokens;
            string callsTok = r.MinCalls == r.MaxCalls
                ? (english ? $"{r.MaxCalls:N0} requests · {maxTok:N0} tokens" : $"{r.MaxCalls:N0} طلب · {maxTok:N0} توكن")
                : (english ? $"{r.MinCalls:N0}–{r.MaxCalls:N0} requests · {minTok:N0}–{maxTok:N0} tokens" : $"{r.MinCalls:N0}–{r.MaxCalls:N0} طلب · {minTok:N0}–{maxTok:N0} توكن");
            string costText = r.IsLocalFree
                ? (english ? "Local · $0.00" : "محلي · $0.00")
                : !r.HasPrice
                    ? (english ? "Unpriced" : "غير مسعّر")
                    : r.MaxCostUsd - r.MinCostUsd >= 0.0001
                        ? $"~{UsagePricingLogic.FormatUsd(r.MinCostUsd)}–{UsagePricingLogic.FormatUsd(r.MaxCostUsd)}"
                        : $"~{UsagePricingLogic.FormatUsd(r.MaxCostUsd)}";
            string costBrushKey = r.IsLocalFree
                ? "SuccessFg"
                : !r.HasPrice
                    ? "WarningFg"
                    : "TextPrimary";

            roleItems.Add(new PreRunRolePresentation(english ? r.Role : r.RoleLabel, modelSummary, callsTok, costText, costBrushKey));
        }

        var notes = new List<string>();
        if (est.IsAllLocalFree)
            notes.Add(english ? "Localhost · no API charge. Only token volume is estimated." : "خادم محلي على localhost — مجاني بالكامل (التقدير لعدد التوكنز فقط).");
        else if (est.HasUnknownPrice && est.UnknownPriceModels.Count > 0)
            notes.Add(english
                ? $"Missing local prices for {string.Join("، ", est.UnknownPriceModels)}. Add prices under Usage and cost."
                : $"نماذج بلا تسعير محلي: {string.Join("، ", est.UnknownPriceModels)} — أضف سعرها من «الاستهلاك والتكلفة».");
        if (est.IsRange)
            notes.Add(english ? "The range includes optional dialogue and character review in smart mode." : "النطاق يعكس تدقيق الحوارات والشخصيات في الوضع الذكي مع تخطّي القوائم السليمة.");
        if (est.AnthropicCacheSavedUsd >= 0.0001)
            notes.Add(english
                ? $"Includes the Anthropic system prompt cache discount (~{UsagePricingLogic.FormatUsd(est.AnthropicCacheSavedUsd)})."
                : $"يتضمّن خصم التخزين المؤقت لتعليمات النظام في Anthropic (~{UsagePricingLogic.FormatUsd(est.AnthropicCacheSavedUsd)}).");
        notes.Add(english ? "Approximate local estimate. Actual usage may vary. No data sent." : "تقدير محلي تقريبي دون أي إرسال خارجي؛ قد تختلف الأرقام الفعلية تبعاً لطول الردود أو إعادة المحاولات.");

        return new PreRunCostPresentation(
            IsEmptyScope: false,
            IsAllSharedTm: false,
            ScopeBadge: scopeBadge,
            Headline: headline,
            HeadlineBrushKey: headlineBrushKey,
            TokensText: tokensText,
            ShowSetPriceButton: !est.IsAllLocalFree && est.HasUnknownPrice,
            Savings: savings,
            Roles: roleItems,
            FooterNote: string.Join(" · ", notes));
    }

    internal static string FormatQaSummary(PreBuildQaReport report, bool english) => english
        ? $"Scan errors {report.BlockingScanErrors.Count} · Tokens or conflicts {report.TokenErrors.Count} · Glossary {report.GlossaryViolations.Count} · Pending {report.UntranslatedUnits.Count} · Length {report.LengthWarnings.Count}"
        : report.Summary;

    internal static QaGatePresentation BuildQaGatePresentation(PreBuildQaReport report, bool isBusy, bool english)
    {
        QaBadgePresentation badge = report.Level switch
        {
            QaReadinessLevel.Blocked => new QaBadgePresentation(
                report.BlockingScanErrors.Count > 0
                    ? (english ? "Blocked by scan errors" : "محظور — أخطاء فحص")
                    : (english ? "Invalid lines excluded" : "أخطاء حرجة — ستُستبعد أسطر"),
                "DangerFg", "DangerBg", "DangerFg"),
            QaReadinessLevel.WarningsOnly => new QaBadgePresentation(
                english ? "Warnings" : "جاهز مع تنبيهات",
                "WarningFg", "WarningBg", "WarningFg"),
            _ => new QaBadgePresentation(
                english ? "Ready ✓" : "جاهز ✓",
                "SuccessFg", "SuccessBg", "SuccessFg")
        };

        var categories = new[] { report.TokenErrors, report.GlossaryViolations, report.UntranslatedUnits, report.LengthWarnings };
        var rows = new List<QaCategoryRowPresentation>(4);
        foreach (var category in categories)
        {
            string fgKey = category.Count == 0 ? "SuccessFg" : category.IsBlocking ? "DangerFg" : "WarningFg";
            rows.Add(new QaCategoryRowPresentation(
                category.Count.ToString("N0", CultureInfo.InvariantCulture),
                fgKey,
                category.Count > 0 && !isBusy));
        }

        int lengthTotal = report.LengthWarnings.Count;
        int overflow = report.OverflowUnitIds.Count;
        int mild = Math.Max(0, lengthTotal - overflow);
        string lengthLabel = english
            ? $"UI length warnings · {overflow} critical"
            : lengthTotal == 0 ? "تحذيرات طول الواجهة"
            : overflow > 0 && mild > 0 ? $"تحذيرات طول الواجهة ({overflow:N0} فيض حرج · {mild:N0} تنبيه خفيف)"
            : overflow > 0 ? $"تحذيرات طول الواجهة ({overflow:N0} فيض حرج)"
            : $"تحذيرات طول الواجهة ({mild:N0} تنبيه خفيف)";

        bool hasLength = lengthTotal > 0;
        string chipText = hasLength
            ? (english ? $"Length warnings ({lengthTotal:N0})" : $"تحذيرات الطول ({lengthTotal:N0})")
            : (english ? "Length warnings" : "تحذيرات الطول");

        return new QaGatePresentation(
            badge,
            FormatQaSummary(report, english),
            rows,
            lengthLabel,
            CanFixLengthBot: lengthTotal > 0 && !isBusy,
            ExpandDetails: report.Level is QaReadinessLevel.WarningsOnly or QaReadinessLevel.Blocked,
            ShowLengthChip: hasLength,
            LengthChipText: chipText);
    }

    internal static LengthAuditBannerPresentation BuildLengthAuditBanner(PreBuildQaReport report, bool english)
    {
        int total = report.LengthWarnings.Count;
        int overflow = report.OverflowUnitIds.Count;
        int mild = Math.Max(0, total - overflow);

        string title = english ? $"UI length warnings · {total:N0} lines" : $"تحذيرات طول الواجهة: {total:N0} سطر";
        string detail = overflow > 0 && mild > 0
            ? (english ? $"{overflow:N0} critical overflows · {mild:N0} near the recommended limit." : $"{overflow:N0} فيض حرج (تتجاوز الحد بوضوح) · {mild:N0} تنبيه خفيف. اختصار الفيض الحرج فقط أوفر للتوكنز.")
            : overflow > 0
                ? (english ? $"{overflow:N0} lines exceed the recommended character limit." : $"{overflow:N0} سطر بفيض حرج يتجاوز حد الأحرف المقترح.")
                : (english ? $"{mild:N0} lines near the recommended character limit." : $"{mild:N0} تنبيه خفيف قريب من حد الأحرف المقترح.");
        string shortenOverflowLabel = english
            ? $"Shorten critical overflows only ({overflow:N0})"
            : $"اختصار الفيض الحرج فقط بالبوت ({overflow:N0})";

        return new LengthAuditBannerPresentation(title, detail, shortenOverflowLabel, ShowShortenOverflow: overflow > 0 && overflow < total);
    }

    internal static string BuildQaConfirmSection(PreBuildQaReport? report, bool english)
    {
        if (report == null) return "";
        if (!report.HasBlockers && report.GlossaryViolations.Count == 0 && report.LengthWarnings.Count == 0
            && report.UntranslatedUnits.Count == 0)
            return "";

        if (english)
            return "\n\n" + FormatQaSummary(report, english: true)
                + (report.HasBlockers ? "\nLines with token errors or conflicts are excluded." : "");

        var sb = new StringBuilder();
        sb.Append("\n\n");
        if (report.BlockingScanErrors.Count > 0)
        {
            sb.Append("⛔ أخطاء فحص تمنع البناء: ").Append(report.Summary).Append('\n');
            sb.Append("يجب معالجة أخطاء الفحص وإعادة الفحص قبل التثبيت.");
        }
        else if (report.HasBlockers)
        {
            sb.Append("⚠ أخطاء حرجة من بوابة الجاهزية: ").Append(report.Summary).Append('\n');
            sb.Append("ستُستبعد أسطر الرموز المفقودة أو المتعارضة من البناء تلقائياً وتبقى بنصّها الأصلي — يُنصح بإصلاحها في المحرّر أولاً.");
        }
        else
        {
            sb.Append("⚠ تنبيهات بوابة الجاهزية (لا تمنع التثبيت):");
        }
        foreach (var category in new[] { report.GlossaryViolations, report.UntranslatedUnits, report.LengthWarnings })
        {
            if (category.Count > 0)
                sb.Append("\n• ").Append(category.Title).Append(": ").Append(category.Count.ToString("N0", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }
}

using System.IO;
using Locara.Core;

namespace Locara.Desktop;

internal sealed record ChatBridgeStatus(string Text, string BrushKey);

internal static class ChatBridgeViewLogic
{
    internal static int GetPreviewRowStateRank(ChatBridgeReplyItem item) =>
        item.HasTokenError ? 2 : item.HasAnyWarning ? 1 : 0;

    internal static string FormatPreviewRowStatus(ChatBridgeReplyItem item, bool english, Func<string, string>? formatDiagnostic = null)
    {
        Func<string, string> diag = formatDiagnostic ?? (text => text);
        if (item.HasTokenError)
            return (english ? "Placeholder error · " : "خطأ رموز: ") + diag(item.TokenWarning);

        var parts = new List<string>();
        if (item.GlossaryWarning.Length > 0) parts.Add(diag(item.GlossaryWarning));
        if (item.LengthWarning.Length > 0) parts.Add(diag(item.LengthWarning));
        return parts.Count == 0
            ? (english ? "Ready ✓" : "جاهز ✓")
            : string.Join(" · ", parts);
    }

    internal static ChatBridgeUnitFilter ParseUnitFilterTag(string? tag) => tag switch
    {
        "drafts" => ChatBridgeUnitFilter.DraftsForReview,
        "all" => ChatBridgeUnitFilter.AllUnits,
        _ => ChatBridgeUnitFilter.PendingOnly
    };

    internal static string UnitFilterToTag(ChatBridgeUnitFilter filter) => filter switch
    {
        ChatBridgeUnitFilter.DraftsForReview => "drafts",
        ChatBridgeUnitFilter.AllUnits => "all",
        _ => "pending"
    };

    internal static (string Pending, string Drafts, string All) FormatFilterLabels(ChatBridgeScopeCounts counts, bool english) =>
    (
        english ? $"Pending only ({counts.Pending:N0})" : $"النصوص المعلّقة فقط ({counts.Pending:N0})",
        english ? $"Drafts for review ({counts.Drafts:N0})" : $"المسودات للمراجعة ({counts.Drafts:N0})",
        english ? $"All lines · retranslate ({counts.Total:N0})" : $"كل النصوص — إعادة ترجمة ({counts.Total:N0})"
    );

    internal static string DescribeZeroUnits(
        ChatBridgeScopeCounts counts,
        ChatBridgeUnitFilter filter,
        int totalSavedCount,
        int remainingCount,
        bool english)
    {
        if (totalSavedCount > 0 && remainingCount == 0)
            return english
                ? "All available lines in this scope have been processed for this session."
                : "اكتملت معالجة النصوص المتاحة في هذا النطاق لهذه الجلسة.";
        if (counts.Total == 0)
            return english
                ? "No lines found. Scan the project files first."
                : "لم يُعثر على نصوص في المشروع — افحص ملفات اللعبة أولاً من المرحلة 1 (المصدر والملفات).";

        return filter switch
        {
            ChatBridgeUnitFilter.PendingOnly => english
                ? $"No pending lines. There are {counts.Drafts:N0} drafts and {counts.Approved:N0} approved lines."
                : $"لا توجد نصوص معلّقة (0) — يوجد {counts.Drafts:N0} مسودة و{counts.Approved:N0} معتمد؛ اختر «المسودات» أو «كل النصوص» من «نطاق السطور» أعلاه.",
            ChatBridgeUnitFilter.DraftsForReview => english
                ? $"No drafts to review. There are {counts.Pending:N0} pending and {counts.Approved:N0} approved lines."
                : $"لا توجد مسودات قيد المراجعة (0) — يوجد {counts.Pending:N0} معلّق و{counts.Approved:N0} معتمد.",
            _ => english ? "No lines match this filter." : "لا توجد نصوص مطابقة للفلتر المختار حالياً."
        };
    }

    internal static bool ShouldDefaultToAgentPack(int totalPendingInScope) => totalPendingInScope > 250;

    internal static int ClampCopyPasteBatchSize(string? tag) =>
        int.TryParse(tag, out int n) ? Math.Clamp(n, 1, 200) : 40;

    internal static int ClampPackBatchSize(string? tag) =>
        int.TryParse(tag, out int n) ? Math.Clamp(n, 20, 500) : 150;

    internal static string FormatCopyPasteBatchSummary(ChatBridgeBatch batch, int totalSavedCount, bool english) =>
        (english ? $"Scope · {batch.TotalPendingInScope:N0} lines (~{batch.EstimatedTotalBatches:N0} batches) · " : $"في النطاق المختار: {batch.TotalPendingInScope:N0} نص (~{batch.EstimatedTotalBatches:N0} دفعة) · ")
        + (english ? $"This batch · {batch.Entries.Count:N0} lines (~{batch.EstimatedPromptTokens:N0} tokens) · " : $"الدفعة الحالية: {batch.Entries.Count:N0} نص (~{batch.EstimatedPromptTokens:N0} توكن) · ")
        + (english ? $"Section · {batch.Section} · Saved {totalSavedCount:N0}" : $"القسم: {batch.Section} · المحفوظ: {totalSavedCount:N0}");

    internal static string FormatAgentPackSummary(
        int remainingCount,
        int packSize,
        int totalSavedCount,
        string zeroUnitsMessage,
        bool english)
    {
        int files = remainingCount == 0 ? 0 : (int)Math.Ceiling((double)remainingCount / packSize);
        return remainingCount == 0
            ? zeroUnitsMessage
            : (english
                ? $"Ready to export {remainingCount:N0} lines ({files:N0} files × {packSize} lines) · Saved this session {totalSavedCount:N0}"
                : $"جاهز للتصدير: {remainingCount:N0} نص ({files:N0} ملف دفعة × {packSize} نص) · المحفوظ في الجلسة: {totalSavedCount:N0}");
    }

    internal static ChatBridgeStatus FormatCopyPasteParseStatus(
        ChatBridgeParseResult parse,
        int batchEntryCount,
        bool english,
        Func<string, string>? formatDiagnostic = null)
    {
        Func<string, string> diag = formatDiagnostic ?? (text => text);
        if (!parse.IsValid)
        {
            string message = parse.Error.Length > 0
                ? diag(parse.Error)
                : (english ? "No matching translations found in the reply." : "لم يُعثر على ترجمات مطابقة في الرد.");
            return new ChatBridgeStatus(message, "DangerFg");
        }

        int tokenErrors = parse.Items.Count(i => i.HasTokenError);
        int saveable = parse.Items.Count - tokenErrors;
        int warnings = parse.Items.Count(i => !i.HasTokenError && i.HasAnyWarning);

        var parts = new List<string>
        {
            english ? $"Ready to save {saveable:N0} of {batchEntryCount:N0}" : $"جاهز للحفظ: {saveable:N0} من {batchEntryCount:N0}"
        };
        if (parse.MissingWireIds.Count > 0)
            parts.Add(english ? $"Missing {parse.MissingWireIds.Count:N0}" : $"مفقود: {parse.MissingWireIds.Count:N0}");
        if (tokenErrors > 0)
            parts.Add(english ? $"Placeholder errors to skip · {tokenErrors:N0}" : $"أخطاء رموز (ستُتخطّى): {tokenErrors:N0}");
        if (warnings > 0)
            parts.Add(english ? $"Glossary or length notes · {warnings:N0}" : $"ملاحظات معجم/طول: {warnings:N0}");

        string brush = warnings > 0 || tokenErrors > 0 || parse.MissingWireIds.Count > 0 ? "WarningFg" : "SuccessFg";
        return new ChatBridgeStatus(string.Join(" · ", parts), brush);
    }

    internal static ChatBridgeStatus FormatAgentPackPreviewStatus(
        AgentPackImportPreview preview,
        bool english,
        Func<string, string>? formatDiagnostic = null)
    {
        Func<string, string> diag = formatDiagnostic ?? (text => text);
        var parts = new List<string>
        {
            english ? $"Translated batches · {preview.TranslatedBatchesFound:N0}/{preview.TotalBatchesInPack:N0}" : $"الدفعات المترجمة: {preview.TranslatedBatchesFound:N0}/{preview.TotalBatchesInPack:N0}",
            english ? $"Ready to save · {preview.ReadyCount:N0}" : $"جاهز للحفظ: {preview.ReadyCount:N0}"
        };
        if (preview.MissingEntryCount > 0)
        {
            string separator = english ? ", " : "، ";
            string details = string.Join(separator, preview.MissingEntriesByBatch.Take(5)
                .Select(x => english ? $"Batch {x.Key} · {x.Value}" : $"دفعة {x.Key}: {x.Value}"));
            parts.Add((english ? $"Missing lines in replies · {preview.MissingEntryCount:N0} (" : $"أسطر مفقودة داخل ملفات الرد: {preview.MissingEntryCount:N0} (") + details + ")");
        }
        if (preview.TokenErrorCount > 0)
            parts.Add(english ? $"Placeholder errors to skip · {preview.TokenErrorCount:N0}" : $"أخطاء رموز (ستُتخطّى): {preview.TokenErrorCount:N0}");
        if (preview.StaleOrAlreadyTranslatedCount > 0)
            parts.Add(english ? $"Already completed or changed · {preview.StaleOrAlreadyTranslatedCount:N0}" : $"مُنجَز/متغيّر مسبقاً: {preview.StaleOrAlreadyTranslatedCount:N0}");
        if (preview.GlossaryWarningCount > 0)
            parts.Add(english ? $"Glossary notes · {preview.GlossaryWarningCount:N0}" : $"ملاحظات معجم: {preview.GlossaryWarningCount:N0}");
        if (preview.LengthWarningCount > 0)
            parts.Add(english ? $"Too long · {preview.LengthWarningCount:N0}" : $"طول زائد: {preview.LengthWarningCount:N0}");
        if (preview.ParseErrors.Count > 0)
            parts.Add(english ? $"JSON read errors · {preview.ParseErrors.Count:N0}" : $"أخطاء قراءة JSON: {preview.ParseErrors.Count:N0}");

        string text = string.Join(" · ", parts)
            + (preview.ParseErrors.Count > 0 ? "\n" + string.Join("\n", preview.ParseErrors.Take(3).Select(diag)) : "");

        int warningCount = preview.ParseErrors.Count + preview.TokenErrorCount + preview.MissingEntryCount + preview.MissingBatchFiles
            + preview.StaleOrAlreadyTranslatedCount + preview.GlossaryWarningCount + preview.LengthWarningCount;
        string brush = warningCount > 0 ? "WarningFg" : preview.ReadyCount > 0 ? "SuccessFg" : "TextSecondary";
        return new ChatBridgeStatus(text, brush);
    }

    internal static string BuildAgentPackPrompt(string packDir, bool english)
    {
        string instructionsPath = Path.Combine(packDir, "INSTRUCTIONS.md");
        return english
            ? $"Read `{instructionsPath}` and follow all rules in it. Translate all batches in `batches/` into Arabic. Write flat JSON replies with matching filenames in `translated/`. Preserve every `id` exactly as supplied without renumbering. Skip files already complete in `translated/`."
            : $"اقرأ ملف التعليمات `{instructionsPath}` ثم عرّب جميع ملفات الدفعات داخل `batches/` واكتب النتائج في `translated/` بنفس الأسماء بصيغة JSON مسطّحة مع الحفاظ حرفياً على كل قيمة `id` كما وردت في ملف الدفعة (دون إعادة ترقيم) حسب القواعد الصارمة المذكورة في الملف. تخطَّ أي ملف موجود ومكتمل مسبقاً في `translated/`.";
    }

    internal static string? BuildApprovedChangesWarning(IReadOnlyList<ChatBridgeReplyItem> items, bool autoApprove, bool english)
    {
        int count = items.Count(i => !i.HasTokenError && i.Unit.Status == "approved");
        int direct = autoApprove ? items.Count(i => !i.HasTokenError) : 0;
        var warnings = new List<string>();
        if (direct > 0)
            warnings.Add(english
                ? $"Automatic approval is on. Up to {direct:N0} lines may be approved without your review."
                : $"اخترت الاعتماد التلقائي. قد يُعتمد {direct:N0} سطرًا مباشرة دون مراجعتك.");
        if (count > 0)
            warnings.Add(english
                ? $"This batch may replace {count:N0} approved lines."
                : $"قد تستبدل هذه الدفعة {count:N0} سطرًا معتمدًا.");
        if (warnings.Count == 0) return null;
        warnings.Add(english ? "Continue?" : "هل تريد المتابعة؟");
        return string.Join("\n\n", warnings);
    }

    internal static ChatBridgeStatus FormatCopyPasteApplyStatus(
        int appliedCount,
        int skippedStaleCount,
        bool hasNextBatch,
        bool partial,
        bool english)
    {
        string text = (english ? $"Saved {appliedCount:N0} translations." : $"حُفظت {appliedCount:N0} ترجمة.")
            + (hasNextBatch ? (english ? " Next batch ready to copy." : " الدفعة التالية جاهزة للنسخ.") : "")
            + (partial ? (english ? " Check skipped lines." : " راجع الأسطر المتخطاة.") : "")
            + (skippedStaleCount > 0 ? (english ? $" · Changed lines {skippedStaleCount:N0}" : $" · أسطر تغيّرت: {skippedStaleCount:N0}") : "");
        return new ChatBridgeStatus(text, partial ? "WarningFg" : "SuccessFg");
    }

    internal static ChatBridgeStatus FormatAgentPackApplyStatus(
        AgentPackImportPreview preview,
        ChatBridgeApplyResult result,
        bool partial,
        bool english)
    {
        string text = (english ? $"Saved {result.AppliedCount:N0} translations to this project" : $"تم حفظ {result.AppliedCount:N0} ترجمة في المشروع")
            + (result.ApprovedCount > 0 ? (english ? $" (approved {result.ApprovedCount:N0})" : $" (معتمد: {result.ApprovedCount:N0})") : "")
            + (result.SkippedTokenErrorCount > 0 ? (english ? $" · Placeholder errors skipped {result.SkippedTokenErrorCount:N0}" : $" · تخطّي أخطاء رموز: {result.SkippedTokenErrorCount:N0}") : "")
            + (result.SkippedStaleCount > 0 ? (english ? $" · Changed lines {result.SkippedStaleCount:N0}" : $" · أسطر تغيّرت: {result.SkippedStaleCount:N0}") : "")
            + (preview.MissingEntryCount > 0 ? (english ? $" · Missing lines {preview.MissingEntryCount:N0}" : $" · أسطر مفقودة: {preview.MissingEntryCount:N0}") : "")
            + (preview.MissingBatchFiles > 0 ? (english ? $" · {preview.MissingBatchFiles:N0} batch files still untranslated." : $" · متبقٍ {preview.MissingBatchFiles:N0} ملف دفعة غير مترجم بعد.") : "");
        return new ChatBridgeStatus(text, partial ? "WarningFg" : "SuccessFg");
    }
}

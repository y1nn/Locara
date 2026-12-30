using System.Text;
using Locara.Core;

namespace Locara.Desktop;

internal sealed record EditorView(string Search, string Filter, int Offset);

internal sealed record EditorCategoryCacheKey(
    string ProjectPath,
    string ScanVersion,
    string Search,
    string Filter,
    ContentCategory CategoryFilter,
    string IdsKey);

internal sealed record EditorCategoryCacheEntry(
    EditorCategoryCacheKey Key,
    string Engine,
    List<string> MatchedIds);

internal sealed record EditorPageData(
    List<Unit> Rows,
    int TotalCount,
    string Engine,
    string ScanVersion,
    List<string>? CachedCategoryIds = null,
    EditorCategoryCacheKey? CategoryCacheKey = null);

internal enum EditorAttentionBannerKind
{
    None,
    ReadOnlyRun,
    GlossaryAudit,
    LengthAudit,
    BotNotesAudit,
    Drafts
}

internal sealed record TokenChipItem(string Token, string Label, bool IsSatisfied);

internal sealed record NeighborSliceItem(string Source, string TargetPreview, bool IsCurrent, bool UseRtlDirection);

internal sealed record LengthGuardPresentation(
    string LengthText,
    bool ShowPanel,
    double FillPercent,
    string StatusText,
    string BudgetText,
    string ForegroundKey,
    string BackgroundKey,
    string BorderKey);

internal static class EditorViewLogic
{
    internal static string BuildUnitIdFilterKey(IReadOnlySet<string>? ids)
    {
        if (ids == null || ids.Count == 0) return "";
        var sorted = ids.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        return Identity.Hash(Encoding.UTF8.GetBytes(string.Join('\n', sorted)));
    }

    internal static List<string> SlicePageIds(List<string> matchedIds, int pageOffset, int limit)
    {
        int safeOffset = Math.Max(0, pageOffset);
        if (safeOffset >= matchedIds.Count || limit <= 0)
            return [];
        int count = Math.Min(limit, matchedIds.Count - safeOffset);
        return matchedIds.GetRange(safeOffset, count);
    }

    internal static EditorPageData ReadEditorPage(
        ProjectStore project,
        EditorView view,
        IReadOnlySet<string>? filterUnitIds = null,
        ContentCategory categoryFilter = ContentCategory.All,
        string idsKey = "")
    {
        var projSettings = new ProjectSettings(project);
        string engine = projSettings.ScannedEngine;
        string scanVersion = projSettings.ScanVersion;
        int safeOffset = Math.Max(0, view.Offset);

        if (categoryFilter == ContentCategory.All)
        {
            var page = project.FilteredUnitsPage(view.Search, view.Filter, filterUnitIds, categoryFilter, engine, safeOffset, limit: 100);
            return new(page.Rows, page.TotalCount, engine, scanVersion);
        }

        var matchedIds = project.FilteredUnitIds(view.Search, view.Filter, filterUnitIds, categoryFilter, engine);
        var pageIds = SlicePageIds(matchedIds, safeOffset, limit: 100);
        var rows = pageIds.Count == 0 ? [] : project.UnitsByExactIds(pageIds);
        var cacheKey = new EditorCategoryCacheKey(project.DirectoryPath, scanVersion, view.Search, view.Filter, categoryFilter, idsKey);
        return new(rows, matchedIds.Count, engine, scanVersion, matchedIds, cacheKey);
    }

    internal static EditorAttentionBannerKind ResolveAttentionBanner(
        bool editorRunLocked,
        string reviewStatus,
        bool hasGlossaryViolations,
        bool hasLengthWarnings,
        bool hasBotNotes,
        int editorDraftCount)
    {
        if (editorRunLocked) return EditorAttentionBannerKind.ReadOnlyRun;
        return reviewStatus switch
        {
            "glossary" when hasGlossaryViolations => EditorAttentionBannerKind.GlossaryAudit,
            "length" when hasLengthWarnings => EditorAttentionBannerKind.LengthAudit,
            "bot-notes" when hasBotNotes => EditorAttentionBannerKind.BotNotesAudit,
            _ when editorDraftCount > 0 => EditorAttentionBannerKind.Drafts,
            _ => EditorAttentionBannerKind.None
        };
    }

    internal static ContentCategory ParseCategoryFilterTag(string? tag) => (tag ?? "all") switch
    {
        "dialogue" => ContentCategory.DialogueAndSubtitles,
        "ui" => ContentCategory.UiAndSettings,
        "lore" => ContentCategory.LoreQuestsAndItems,
        "general" => ContentCategory.GeneralOther,
        _ => ContentCategory.All
    };

    internal static ContentCategory NormalizeSelectedCategories(ContentCategory mask) =>
        (mask & ContentCategory.All) == ContentCategory.None
            ? ContentCategory.All
            : mask & ContentCategory.All;

    internal static string FormatCategoryShortLabel(ContentCategory category, bool english) => !english
        ? ContentCategoryClassifier.GetShortArabicLabel(category)
        : category switch
        {
            ContentCategory.DialogueAndSubtitles => "Dialogue",
            ContentCategory.UiAndSettings => "Menus",
            ContentCategory.LoreQuestsAndItems => "Quests and items",
            _ => "General"
        };

    internal static string FormatUnitStatusLabel(string? status, bool english) => status switch
    {
        "approved" => english ? "Approved" : "معتمد",
        "pending" => english ? "Pending" : "معلّق",
        "conflict" => english ? "Conflict" : "تعارض",
        _ => english ? "Draft" : "مسودة"
    };

    internal static string FormatRowPosition(int offset, int selectedIndex, int totalCount) =>
        $"{offset + selectedIndex + 1:N0} / {totalCount:N0}";

    internal static string FormatInspectorMeta(Unit row, string scannedEngine, ContentCategory selectedCategories, bool english)
    {
        ContentCategory rowCat = ContentCategoryClassifier.ClassifyUnit(row, scannedEngine);
        string catLabel = FormatCategoryShortLabel(rowCat, english);
        string excludedPart = selectedCategories != ContentCategory.All
            && (rowCat & selectedCategories) == ContentCategory.None
            ? (english ? " · Outside selected categories" : " · خارج فئات التعريب المختارة")
            : "";
        string contextPart = string.IsNullOrWhiteSpace(row.Context) ? "" : $" · {row.Context}";
        string state = FormatUnitStatusLabel(row.Status, english);
        return $"{state} · [{catLabel}] · {row.Path} · {row.Locator}{contextPart}{excludedPart}";
    }

    internal static List<NeighborSliceItem> BuildNeighborSlice(IReadOnlyList<Unit> pageUnits, Unit selectedRow, bool english)
    {
        var neighbors = new List<NeighborSliceItem>();
        int idx = -1;
        for (int i = 0; i < pageUnits.Count; i++)
        {
            if (ReferenceEquals(pageUnits[i], selectedRow) || pageUnits[i].Equals(selectedRow))
            {
                idx = i;
                break;
            }
        }
        if (idx < 0) return neighbors;

        int start = Math.Max(0, idx - 2);
        int end = Math.Min(pageUnits.Count - 1, idx + 2);
        for (int i = start; i <= end; i++)
        {
            var u = pageUnits[i];
            if (i != idx && !string.Equals(u.Path, selectedRow.Path, StringComparison.Ordinal)) continue;
            bool isCurrent = i == idx;
            bool emptyTarget = string.IsNullOrWhiteSpace(u.Target);
            string tgt = emptyTarget
                ? (english ? "(awaiting translation)" : "(بانتظار الترجمة)")
                : u.Target;
            bool useRtl = !(english && emptyTarget);
            neighbors.Add(new NeighborSliceItem(u.Source, tgt, isCurrent, useRtl));
        }
        return neighbors;
    }

    internal static string FormatGlossaryAlert(IReadOnlyList<GlossaryTermViolation> violations, bool english)
    {
        if (violations.Count == 0) return "";
        string prefix = english ? "Manual glossary mismatch · " : "مخالفة معجم يدوي: ";
        return prefix + string.Join(" · ",
            violations.Select(v => english
                ? $"{v.TermSource} → expected {v.ExpectedArabic}"
                : $"«{v.TermSource}» ← المطلوب «{v.ExpectedArabic}»"));
    }

    internal static LengthGuardPresentation BuildLengthGuardPresentation(
        Unit? row,
        string source,
        string target,
        string scannedEngine,
        bool english)
    {
        var lengthEval = UiLengthGuard.Evaluate(source, target, row?.Context, row?.Locator, scannedEngine);
        string charsUnit = english ? "chars" : "حرف";
        string lengthText = lengthEval.Severity != UiLengthSeverity.NotApplicable && lengthEval.RecommendedMaxLength > 0
            ? $"{lengthEval.VisibleTargetLength:N0} / {lengthEval.VisibleSourceLength:N0} {charsUnit} (UI ≤{lengthEval.RecommendedMaxLength:N0})"
            : $"{target.Length:N0} / {source.Length:N0} {charsUnit}";

        if (lengthEval.Severity == UiLengthSeverity.NotApplicable || string.IsNullOrWhiteSpace(target))
            return new LengthGuardPresentation(lengthText, false, 0, "", "", "SuccessFg", "BgSubtle", "BorderSubtle");

        string statusText = english ? $"UI length · {lengthEval.Severity}" : lengthEval.Summary;
        string budgetText = $"{lengthEval.VisibleTargetLength:N0} / ≤{lengthEval.RecommendedMaxLength:N0}";
        string fgKey = lengthEval.Severity switch
        {
            UiLengthSeverity.Overflow => "DangerFg",
            UiLengthSeverity.Warning => "WarningFg",
            _ => "SuccessFg"
        };
        string bgKey = lengthEval.Severity switch
        {
            UiLengthSeverity.Overflow => "DangerBg",
            UiLengthSeverity.Warning => "WarningBg",
            _ => "BgSubtle"
        };
        string borderKey = lengthEval.Severity switch
        {
            UiLengthSeverity.Overflow => "DangerFg",
            UiLengthSeverity.Warning => "WarningFg",
            _ => "BorderSubtle"
        };

        return new LengthGuardPresentation(lengthText, true, lengthEval.FillPercent, statusText, budgetText, fgKey, bgKey, borderKey);
    }

    internal static List<TokenChipItem> BuildTokenChips(IReadOnlyList<TokenInspection> inspections) =>
        inspections.Select(t =>
        {
            string countBadge = t.ExpectedCount > 1 ? $" ({t.PresentCount}/{t.ExpectedCount})" : (t.IsSatisfied ? " ✓" : "");
            return new TokenChipItem(t.Token, t.Token + countBadge, t.IsSatisfied);
        }).ToList();

    internal static string FormatReviewReasons(ReviewReason reasons, bool english)
    {
        var labels = new List<string>();
        void Add(ReviewReason flag, string ar, string en)
        {
            if ((reasons & flag) != 0) labels.Add(english ? en : ar);
        }
        Add(ReviewReason.Format, "رموز أو تنسيق أو تعارض", "Placeholders, formatting or conflict");
        Add(ReviewReason.Untranslated, "النص فارغ أو مطابق للأصل", "Empty or unchanged text");
        Add(ReviewReason.Glossary, "مخالفة المعجم", "Glossary mismatch");
        Add(ReviewReason.Length, "تحقق من الطول", "Check length");
        Add(ReviewReason.Reviewer, "ملاحظة من المراجع", "Reviewer note");
        Add(ReviewReason.DifferentSources, "ترجمة واحدة لنصوص مختلفة", "Same translation for different sources");
        Add(ReviewReason.Context, "ترجمات مختلفة للأصل نفسه، راجع السياق", "Different translations for the same source. Check context");
        Add(ReviewReason.AddedDetails, "قد توجد تفاصيل مضافة", "Possible added details");
        Add(ReviewReason.DialogueStructure, "خلل في بنية الحوار", "Dialogue structure");
        Add(ReviewReason.DialogueMeaning, "تحقّق من الحوار في سياقه", "Check dialogue in context");
        return (english ? "Last check · " : "آخر فحص · ") + string.Join(" · ", labels);
    }
}

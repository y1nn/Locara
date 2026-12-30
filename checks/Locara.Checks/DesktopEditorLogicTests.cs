using Locara.Core;
using Locara.Desktop;
using Xunit;

namespace Locara.Checks;

public sealed class DesktopEditorLogicTests
{
    [Fact]
    public void EditorPagingCacheKeysAndReadEditorPageWorkWithProjectStore()
    {
        Assert.Equal("", EditorViewLogic.BuildUnitIdFilterKey(null));
        Assert.Equal("", EditorViewLogic.BuildUnitIdFilterKey(new HashSet<string>()));

        string keyA = EditorViewLogic.BuildUnitIdFilterKey(new HashSet<string> { "u2", "u1", "u3" });
        string keyB = EditorViewLogic.BuildUnitIdFilterKey(new HashSet<string> { "u3", "u1", "u2" });
        Assert.Equal(keyA, keyB);

        var ids = new List<string> { "a", "b", "c", "d", "e" };
        Assert.Equal(["a", "b"], EditorViewLogic.SlicePageIds(ids, -5, 2));
        Assert.Equal(["d", "e"], EditorViewLogic.SlicePageIds(ids, 3, 5));
        Assert.Empty(EditorViewLogic.SlicePageIds(ids, 10, 5));
        Assert.Empty(EditorViewLogic.SlicePageIds(ids, 0, 0));

        using var ws = new TempWorkspace();
        string gameDir = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        File.WriteAllText(Path.Combine(gameDir, "ui.json"),
            "{\"btn_play\":\"Play\",\"dlg_intro\":\"Hello traveler, welcome to our village.\"}");
        string projDir = ws.PathOf("proj");
        using var store = ProjectStore.Create(projDir, "EditorLogic", gameDir);
        new ProjectService(store).Scan();

        var allPage = EditorViewLogic.ReadEditorPage(store, new EditorView("", "", 0));
        Assert.Equal(2, allPage.TotalCount);
        Assert.Null(allPage.CachedCategoryIds);
        Assert.Null(allPage.CategoryCacheKey);

        var catPage = EditorViewLogic.ReadEditorPage(store, new EditorView("", "", 0),
            categoryFilter: ContentCategory.DialogueAndSubtitles, idsKey: "k");
        Assert.NotNull(catPage.CachedCategoryIds);
        Assert.NotNull(catPage.CategoryCacheKey);
        Assert.Equal(catPage.TotalCount, catPage.CachedCategoryIds!.Count);
    }

    [Fact]
    public void EditorAttentionBannerPrecedenceAndInspectorFormattingStayConsistent()
    {
        Assert.Equal(EditorAttentionBannerKind.ReadOnlyRun,
            EditorViewLogic.ResolveAttentionBanner(true, "glossary", true, true, true, 5));
        Assert.Equal(EditorAttentionBannerKind.GlossaryAudit,
            EditorViewLogic.ResolveAttentionBanner(false, "glossary", true, true, true, 5));
        Assert.Equal(EditorAttentionBannerKind.LengthAudit,
            EditorViewLogic.ResolveAttentionBanner(false, "length", false, true, false, 5));
        Assert.Equal(EditorAttentionBannerKind.BotNotesAudit,
            EditorViewLogic.ResolveAttentionBanner(false, "bot-notes", false, false, true, 5));
        Assert.Equal(EditorAttentionBannerKind.Drafts,
            EditorViewLogic.ResolveAttentionBanner(false, "", false, false, false, 2));
        Assert.Equal(EditorAttentionBannerKind.None,
            EditorViewLogic.ResolveAttentionBanner(false, "", false, false, false, 0));

        Assert.Equal(ContentCategory.DialogueAndSubtitles, EditorViewLogic.ParseCategoryFilterTag("dialogue"));
        Assert.Equal(ContentCategory.UiAndSettings, EditorViewLogic.ParseCategoryFilterTag("ui"));
        Assert.Equal(ContentCategory.LoreQuestsAndItems, EditorViewLogic.ParseCategoryFilterTag("lore"));
        Assert.Equal(ContentCategory.GeneralOther, EditorViewLogic.ParseCategoryFilterTag("general"));
        Assert.Equal(ContentCategory.All, EditorViewLogic.ParseCategoryFilterTag("other"));
        Assert.Equal(ContentCategory.All, EditorViewLogic.NormalizeSelectedCategories(ContentCategory.None));
        Assert.Equal(ContentCategory.UiAndSettings, EditorViewLogic.NormalizeSelectedCategories(ContentCategory.UiAndSettings));

        var u1 = new Unit { Id = "id1", Path = "scene.json", Locator = "k1", Source = "Start", Target = "ابدأ", Status = "approved", Context = "menu" };
        var u2 = new Unit { Id = "id2", Path = "scene.json", Locator = "k2", Source = "Options", Target = "", Status = "pending", Context = "menu" };
        var u3 = new Unit { Id = "id3", Path = "other.json", Locator = "k3", Source = "Other file", Target = "ملف آخر", Status = "review" };

        string metaEn = EditorViewLogic.FormatInspectorMeta(u1, "generic", ContentCategory.DialogueAndSubtitles, english: true);
        Assert.Contains("Approved", metaEn, StringComparison.Ordinal);
        Assert.Contains("Outside selected categories", metaEn, StringComparison.Ordinal);
        Assert.Equal("101 / 250", EditorViewLogic.FormatRowPosition(100, 0, 250));

        var neighborsEn = EditorViewLogic.BuildNeighborSlice([u1, u2, u3], u1, english: true);
        Assert.Equal(2, neighborsEn.Count); // Excludes u3 from different path.
        Assert.True(neighborsEn[0].IsCurrent);
        Assert.True(neighborsEn[0].UseRtlDirection);
        Assert.False(neighborsEn[1].UseRtlDirection); // English awaiting-translation placeholder stays LTR.
        Assert.Equal("(awaiting translation)", neighborsEn[1].TargetPreview);

        var neighborsAr = EditorViewLogic.BuildNeighborSlice([u1, u2, u3], u1, english: false);
        Assert.True(neighborsAr[1].UseRtlDirection);
        Assert.Equal("(بانتظار الترجمة)", neighborsAr[1].TargetPreview);

        Assert.Equal("", EditorViewLogic.FormatGlossaryAlert([], english: true));
        string alertEn = EditorViewLogic.FormatGlossaryAlert([new GlossaryTermViolation("Guild", "نقابة", IsExactSourceMatch: false)], english: true);
        Assert.Contains("Guild → expected نقابة", alertEn, StringComparison.Ordinal);

        var okLen = EditorViewLogic.BuildLengthGuardPresentation(u1, "Play", "ابدأ", "generic", english: true);
        Assert.True(okLen.ShowPanel);
        Assert.Equal("SuccessFg", okLen.ForegroundKey);
        var overflowLen = EditorViewLogic.BuildLengthGuardPresentation(u1, "Play", new string('أ', 40), "generic", english: true);
        Assert.Equal("DangerFg", overflowLen.ForegroundKey);
        Assert.Equal("DangerBg", overflowLen.BackgroundKey);

        var chips = EditorViewLogic.BuildTokenChips(Tokens.Inspect("Hi {0} and {0} plus {1}", "مرحبا {0}", "generic"));
        Assert.Equal(2, chips.Count);
        Assert.Contains("(1/2)", chips[0].Label, StringComparison.Ordinal);
        Assert.False(chips[1].IsSatisfied);

        var allReasons = ReviewReason.Format | ReviewReason.Untranslated | ReviewReason.Glossary | ReviewReason.Length
            | ReviewReason.Reviewer | ReviewReason.DifferentSources | ReviewReason.Context | ReviewReason.AddedDetails
            | ReviewReason.DialogueStructure | ReviewReason.DialogueMeaning;
        string reasonsEn = EditorViewLogic.FormatReviewReasons(allReasons, english: true);
        Assert.StartsWith("Last check · ", reasonsEn, StringComparison.Ordinal);
        Assert.Contains("Dialogue structure", reasonsEn, StringComparison.Ordinal);
        Assert.DoesNotMatch("[ء-ي]", reasonsEn);
        Assert.StartsWith("آخر فحص · ", EditorViewLogic.FormatReviewReasons(allReasons, english: false), StringComparison.Ordinal);
    }
}

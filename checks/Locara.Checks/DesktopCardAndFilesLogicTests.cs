using Locara.Core;
using Locara.Desktop;
using Xunit;

namespace Locara.Checks;

public sealed class DesktopCardAndFilesLogicTests
{
    [Fact]
    public void CostAndQaFormattingPreservesExactPresentationAndGuardSemantics()
    {
        var emptyEst = new PreRunCostEstimate(
            Scope: PreRunEstimateScope.AllPending, Mode: "smart",
            TotalScopeUnits: 0, SharedTmMatchedUnits: 0, SharedTmSavedCharacters: 0,
            UnitsToProcess: 0, EstimatedBatches: 0,
            MinInputTokens: 0, MaxInputTokens: 0, MinOutputTokens: 0, MaxOutputTokens: 0,
            MinTotalTokens: 0, MaxTotalTokens: 0,
            MinCostUsd: 0, MaxCostUsd: 0, SharedTmSavedMinUsd: 0, SharedTmSavedMaxUsd: 0,
            AnthropicCacheSavedUsd: 0, IsRange: false, IsAllLocalFree: false, HasAnyLocalRoute: false,
            HasUnknownPrice: false, UnknownPriceModels: [], Roles: []);
        var emptyView = CostAndQaFormatting.BuildPreRunCostPresentation(emptyEst, english: true);
        Assert.True(emptyView.IsEmptyScope);
        Assert.Equal("$0.00", emptyView.Headline);

        var sharedTmEst = emptyEst with { TotalScopeUnits = 15, SharedTmMatchedUnits = 15, SharedTmSavedMinUsd = 0.05, SharedTmSavedMaxUsd = 0.08 };
        var sharedView = CostAndQaFormatting.BuildPreRunCostPresentation(sharedTmEst, english: true);
        Assert.True(sharedView.IsAllSharedTm);
        Assert.Equal("SuccessFg", sharedView.HeadlineBrushKey);
        Assert.True(sharedView.Savings.ShowTm);

        var role = new PreRunRoleEstimate("translator", "المترجم", "anthropic", "claude-sonnet",
            IsLocalFree: false, HasPrice: true, MinCalls: 2, MaxCalls: 4,
            MinInputTokens: 1000, MaxInputTokens: 2000, MinOutputTokens: 500, MaxOutputTokens: 1000,
            MinCostUsd: 0.02, MaxCostUsd: 0.04, AnthropicCacheSavedUsd: 0.005);
        var activeEst = new PreRunCostEstimate(
            Scope: PreRunEstimateScope.AllPending, Mode: "smart",
            TotalScopeUnits: 20, SharedTmMatchedUnits: 2, SharedTmSavedCharacters: 50,
            UnitsToProcess: 18, EstimatedBatches: 3,
            MinInputTokens: 1000, MaxInputTokens: 2000, MinOutputTokens: 500, MaxOutputTokens: 1000,
            MinTotalTokens: 1500, MaxTotalTokens: 3000,
            MinCostUsd: 0.02, MaxCostUsd: 0.04, SharedTmSavedMinUsd: 0.01, SharedTmSavedMaxUsd: 0.01,
            AnthropicCacheSavedUsd: 0.005, IsRange: true, IsAllLocalFree: false, HasAnyLocalRoute: false,
            HasUnknownPrice: true, UnknownPriceModels: ["custom-x"], Roles: [role]);
        var activeEn = CostAndQaFormatting.BuildPreRunCostPresentation(activeEst, english: true);
        Assert.Equal("· 18 lines · 3 batches · smart", activeEn.ScopeBadge);
        Assert.Equal("Estimated tokens · 1,500–3,000", activeEn.TokensText);
        Assert.True(activeEn.ShowSetPriceButton);
        Assert.True(activeEn.Savings.ShowCache);
        Assert.Single(activeEn.Roles);
        Assert.Equal("translator", activeEn.Roles[0].RoleLabel);

        var activeAr = CostAndQaFormatting.BuildPreRunCostPresentation(activeEst, english: false);
        Assert.Contains("وضع ذكي", activeAr.ScopeBadge, StringComparison.Ordinal);
        Assert.Equal("المترجم", activeAr.Roles[0].RoleLabel);

        var blockedReport = new PreBuildQaReport(
            Level: QaReadinessLevel.Blocked,
            TotalActiveUnits: 10,
            ApprovedUnits: 0,
            DraftUnits: 7,
            TokenErrors: new QaCategoryReport("tokens", "أخطاء الرموز", 2, true, ["u1", "u2"], ""),
            GlossaryViolations: new QaCategoryReport("glossary", "المعجم", 1, false, ["u3"], ""),
            UntranslatedUnits: new QaCategoryReport("pending", "معلق", 3, false, ["u4", "u5", "u6"], ""),
            LengthWarnings: new QaCategoryReport("length", "الطول", 4, false, ["u7", "u8", "u9", "u10"], ""),
            LengthOverflowCount: 2,
            GlossaryAudit: new GlossaryAuditReport(1, 1, []),
            BlockingScanErrors: [],
            LengthOverflowUnitIds: ["u7", "u8"]);

        var qaEn = CostAndQaFormatting.BuildQaGatePresentation(blockedReport, isBusy: false, english: true);
        Assert.Equal("Invalid lines excluded", qaEn.Badge.Text);
        Assert.Equal("DangerFg", qaEn.Badge.ForegroundKey);
        Assert.Equal("UI length warnings · 2 critical", qaEn.LengthLabelText);
        Assert.True(qaEn.CanFixLengthBot);
        Assert.True(qaEn.ExpandDetails);
        Assert.True(qaEn.ShowLengthChip);

        var qaBusy = CostAndQaFormatting.BuildQaGatePresentation(blockedReport, isBusy: true, english: false);
        Assert.False(qaBusy.CanFixLengthBot);
        Assert.All(qaBusy.Rows, r => Assert.False(r.CanFix));
        Assert.Contains("2 فيض حرج · 2 تنبيه خفيف", qaBusy.LengthLabelText, StringComparison.Ordinal);

        var banner = CostAndQaFormatting.BuildLengthAuditBanner(blockedReport, english: true);
        Assert.True(banner.ShowShortenOverflow);
        Assert.Contains("2 critical overflows · 2 near", banner.Detail, StringComparison.Ordinal);

        string confirmEn = CostAndQaFormatting.BuildQaConfirmSection(blockedReport, english: true);
        Assert.Contains("Lines with token errors or conflicts are excluded.", confirmEn, StringComparison.Ordinal);
        string confirmAr = CostAndQaFormatting.BuildQaConfirmSection(blockedReport, english: false);
        Assert.Contains("أخطاء حرجة من بوابة الجاهزية", confirmAr, StringComparison.Ordinal);
    }

    [Fact]
    public void FilesViewLogicHandlesFilteringAesBannersSummaryGuardsAndPreview()
    {
        var translatable = new ScannedFileSnapshot("ui/menu.json", "json", 10, 5, 2, 10, 0,
            FileQualityVerdict.Translatable, "ok", ["Play", "Quit"], Included: true, IncludedUnits: 10, HumanOnlyFilter: false);
        var mixed = new ScannedFileSnapshot("data/mixed.json", "json", 20, 10, 0, 8, 12,
            FileQualityVerdict.Mixed, "mixed", ["Hello"], Included: false, IncludedUnits: 0, HumanOnlyFilter: false);
        var skippedLang = new ScannedFileSnapshot("loc/fr.json", "json", 0, 0, 0, 0, 0,
            FileQualityVerdict.SecondaryLanguage, "fr", [], Included: false, IncludedUnits: 0, HumanOnlyFilter: false);

        Assert.Equal("SuccessFg", FilesViewLogic.VerdictBrushKey(FileQualityVerdict.Translatable));
        Assert.Equal("Skipped", FilesViewLogic.FormatUnitsSummary(false, false, 0, 0, 0, FileQualityVerdict.SecondaryLanguage, english: true));
        Assert.Equal("8/20 (human text)", FilesViewLogic.FormatUnitsSummary(true, true, 8, 20, 0, FileQualityVerdict.Mixed, english: true));
        Assert.Equal("—", FilesViewLogic.FormatSamplesPreview([]));

        Assert.True(FilesViewLogic.MatchesFilter(true, FileQualityVerdict.Translatable, "ui/menu.json", "json", "Play", "included", "play"));
        Assert.False(FilesViewLogic.MatchesFilter(false, FileQualityVerdict.Mixed, "data/mixed.json", "json", "Hello", "included", ""));
        Assert.True(FilesViewLogic.MatchesFilter(false, FileQualityVerdict.Mixed, "data/mixed.json", "json", "Hello", "mixed", "json"));

        var aesInvalid = FilesViewLogic.BuildUnrealAesBanner(new UnrealAesScanNotice(0, 2, ["pakchunk0.pak"]), english: true);
        Assert.True(aesInvalid.Visible);
        Assert.Equal("Edit AES key", aesInvalid.ButtonText);
        Assert.Contains("…", aesInvalid.Detail, StringComparison.Ordinal);

        var aesMissing = FilesViewLogic.BuildUnrealAesBanner(new UnrealAesScanNotice(1, 0, ["pak0.pak"]), english: false);
        Assert.Equal("إدخال مفتاح AES", aesMissing.ButtonText);

        var cleanSummaryEn = FilesViewLogic.BuildFilesSummary([translatable], new UnrealAesScanNotice(0, 0, []), english: true);
        Assert.Equal("Ready · 1 files · 10 lines", cleanSummaryEn.GuardTitle);
        Assert.Equal("SuccessFg", cleanSummaryEn.GuardTitleBrushKey);
        Assert.Equal("1", cleanSummaryEn.NavTag);
        Assert.True(cleanSummaryEn.ShowContinueButton);

        var mixedSummaryEn = FilesViewLogic.BuildFilesSummary([translatable, mixed, skippedLang], new UnrealAesScanNotice(0, 0, []), english: true);
        Assert.Contains("Excluded 1 mixed files", mixedSummaryEn.GuardDetail, StringComparison.Ordinal);
        Assert.Contains("1 other languages excluded", mixedSummaryEn.TranslationGuardText, StringComparison.Ordinal);

        var allExcluded = FilesViewLogic.BuildFilesSummary([mixed], new UnrealAesScanNotice(0, 0, []), english: true);
        Assert.Equal("!", allExcluded.NavTag);
        Assert.False(allExcluded.ShowContinueButton);

        var previewMixed = FilesViewLogic.BuildSelectedFilePreview(mixed, english: true);
        Assert.True(previewMixed.ShowHumanOnlyButton);
        Assert.Contains("1. Hello", previewMixed.SamplesText, StringComparison.Ordinal);

        var previewSkipped = FilesViewLogic.BuildSelectedFilePreview(skippedLang, english: true);
        Assert.False(previewSkipped.ShowHumanOnlyButton);
        Assert.Contains("Skipped extra language analysis", previewSkipped.SamplesText, StringComparison.Ordinal);
    }

    [Fact]
    public void StudioCardFormattingCoversDisclosureWorkflowDeliveryCategoriesFontsAndLanguageSlots()
    {
        Assert.False(StudioCardFormatting.ShouldShowPreRunCostCard(simpleMode: true, modelText: " "));
        Assert.True(StudioCardFormatting.ShouldShowPreRunCostCard(simpleMode: true, modelText: "gpt-4o"));
        Assert.False(StudioCardFormatting.ShouldShowCategoryControls(simpleMode: true, ContentCategory.All));
        Assert.True(StudioCardFormatting.ShouldShowCategoryControls(simpleMode: true, ContentCategory.DialogueAndSubtitles));

        var analysis = new WorkflowAnalysis("unity", ["json"], ["en", "fr"], 4, 2, 1, 1, ["Guild"]);
        var analysisEn = StudioCardFormatting.FormatWorkflowAnalysis(analysis, 10, english: true);
        Assert.True(analysisEn.ShowPanel);
        Assert.Contains("Likely engine · unity", analysisEn.DetectionSummary, StringComparison.Ordinal);
        Assert.Contains("Glossary candidates Guild", analysisEn.AnalysisDetails, StringComparison.Ordinal);

        var est = new PreRunCostEstimate(
            PreRunEstimateScope.AllPending, "smart", 10, 0, 0, 10, 2,
            100, 200, 100, 200, 200, 400, 0.01, 0.02, 0, 0, 0, true, false, false, false, [],
            [new PreRunRoleEstimate("translator", "المترجم", "openai", "gpt-4o", false, true, 2, 2, 100, 100, 100, 100, 0.01, 0.01, 0)]);
        string smartRouteEn = StudioCardFormatting.FormatRecommendedRoute(est, new TeamSettings(BatchSize: 12, SmartReview: true), false, true, 15, english: true);
        Assert.Contains("Smart review", smartRouteEn, StringComparison.Ordinal);
        Assert.Contains("12 lines per batch", smartRouteEn, StringComparison.Ordinal);
        Assert.Contains("~15s sequentially", smartRouteEn, StringComparison.Ordinal);
        string fullRouteEn = StudioCardFormatting.FormatRecommendedRoute(est, new TeamSettings(BatchSize: 12, SmartReview: false), false, false, null, english: true);
        Assert.Contains("Review every line", fullRouteEn, StringComparison.Ordinal);
        Assert.Contains("ETA during run", fullRouteEn, StringComparison.Ordinal);
        Assert.Contains("Local checks", StudioCardFormatting.FormatRecommendedRoute(est, new TeamSettings(FastMode: true), false, false, null, english: true), StringComparison.Ordinal);
        Assert.Contains("Draft review", StudioCardFormatting.FormatRecommendedRoute(est, new TeamSettings(ReviewDrafts: true), false, false, null, english: true), StringComparison.Ordinal);

        var cleanQa = new PreBuildQaReport(
            QaReadinessLevel.Ready,
            TotalActiveUnits: 5,
            ApprovedUnits: 5,
            DraftUnits: 0,
            TokenErrors: new QaCategoryReport("t", "t", 0, true, [], ""),
            GlossaryViolations: new QaCategoryReport("g", "g", 0, false, [], ""),
            UntranslatedUnits: new QaCategoryReport("p", "p", 0, false, [], ""),
            LengthWarnings: new QaCategoryReport("l", "l", 0, false, [], ""),
            LengthOverflowCount: 0,
            GlossaryAudit: new GlossaryAuditReport(0, 0, []),
            BlockingScanErrors: [])
        {
            ApprovedInScope = 5
        };

        var recoveryGuide = StudioCardFormatting.BuildDeliveryGuide(true, InPlaceInstallHealth.RecoveryRequired, cleanQa, english: true);
        Assert.True(recoveryGuide.NeedsRecovery);
        Assert.True(recoveryGuide.ShowRetryInspection);
        Assert.False(recoveryGuide.ShowDirectInstall);

        var previewGuide = StudioCardFormatting.BuildDeliveryGuide(true, InPlaceInstallHealth.Absent, cleanQa, english: true);
        Assert.True(previewGuide.EmphasizePreview);
        Assert.False(previewGuide.EmphasizeDirectInstall);
        Assert.Contains("5 approved lines", previewGuide.HintText, StringComparison.Ordinal);

        var unguided = StudioCardFormatting.BuildDeliveryGuide(false, InPlaceInstallHealth.Absent, cleanQa, english: true);
        Assert.True(unguided.UseDefaultHintResource);
        Assert.True(unguided.EmphasizeDirectInstall);

        var counts = new ContentCategoryCounts(Total: 20, DialogueAndSubtitles: 10, UiAndSettings: 5, LoreQuestsAndItems: 3, GeneralOther: 2);
        Assert.Equal("All categories (20 lines)", StudioCardFormatting.FormatCategoryScopeSummary(counts, ContentCategory.All, "all-pending", english: true));
        Assert.Equal("10 of 20 lines", StudioCardFormatting.FormatCategoryScopeSummary(counts, ContentCategory.DialogueAndSubtitles, "all-pending", english: true));
        Assert.Equal("Using editor filters", StudioCardFormatting.FormatCategoryScopeSummary(counts, ContentCategory.All, "editor-scope", english: true));

        var builtIn = new ArabicFontChoice(ArabicFontCatalog.DefaultFontId, "Cairo — خط عربي", "مضمّن", "Cairo", ResourceName: "Cairo.ttf", IsCustom: false);
        var formattedFont = StudioCardFormatting.FormatDisplayFont(builtIn, english: true);
        Assert.Equal("Cairo (default)", formattedFont.DisplayName);
        Assert.Equal("Built-in", formattedFont.Category);

        Assert.Equal("Invalid TrueType or OpenType font.",
            StudioCardFormatting.FormatFontStatus(new FontCompatibility(false, 0, false, "خط غير صالح"), english: true));
        Assert.Contains("Compatible · 141/141",
            StudioCardFormatting.FormatFontStatus(new FontCompatibility(true, 141, true, "متوافق"), english: true), StringComparison.Ordinal);

        string capEn = StudioCardFormatting.FormatCapabilitySummary(
            new SourceCapability("generic", "", true, true, GameLaunch.None, "Deploy", "Arabic"), english: true, s => s);
        Assert.Contains("General files", capEn, StringComparison.Ordinal);
        Assert.Contains("Reading · Available", capEn, StringComparison.Ordinal);

        Assert.Equal("Original language (usually English)", StudioCardFormatting.FormatLanguageSlotName("", english: true));
        Assert.Contains("French (fr)", StudioCardFormatting.FormatLanguageSlotName("fr", english: true), StringComparison.Ordinal);
        Assert.Equal("Unknown (older installation)", StudioCardFormatting.FormatInstalledLanguageName(null, english: true));
        Assert.True(StudioCardFormatting.IsInstallLanguageChange("fr", "de"));
        Assert.False(StudioCardFormatting.IsInstallLanguageChange("fr", "FR"));

        var partialSlot = new TargetLanguageSlot("fr", "French (fr)", LanguageSlotDeliveryKind.SiblingFiles, 2, 5);
        Assert.Contains("Covers 2 of 5 active files", StudioCardFormatting.FormatTargetLanguageSlotHint(partialSlot, 2, english: true), StringComparison.Ordinal);
        Assert.Equal("Installed ✓", StudioCardFormatting.FormatDirectInstallNavTag(InPlaceInstallHealth.Installed, english: true));
        Assert.Contains("Engine unity", StudioCardFormatting.FormatDirectInstallOriginalDetail("game", "unity", english: true), StringComparison.Ordinal);
    }
}

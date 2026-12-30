using Locara.Core;
using Locara.Desktop;
using Xunit;

namespace Locara.Checks;

public sealed class DesktopChatBridgeLogicTests
{
    private static Unit SampleUnit(string id = "u1", string status = "pending", string source = "Play") =>
        new() { Id = id, Path = "ui.json", Locator = "title", Source = source, Target = "", Status = status };

    [Fact]
    public void PreviewRowRankAndStatusReflectErrorsWarningsAndReady()
    {
        var ready = new ChatBridgeReplyItem("1", SampleUnit(), "ابدأ", "", "", "");
        Assert.Equal(0, ChatBridgeViewLogic.GetPreviewRowStateRank(ready));
        Assert.Equal("جاهز ✓", ChatBridgeViewLogic.FormatPreviewRowStatus(ready, english: false));
        Assert.Equal("Ready ✓", ChatBridgeViewLogic.FormatPreviewRowStatus(ready, english: true));

        var warned = new ChatBridgeReplyItem("2", SampleUnit(), "ابدأ", "", "Glossary note", "Too long");
        Assert.Equal(1, ChatBridgeViewLogic.GetPreviewRowStateRank(warned));
        Assert.Equal("Glossary note · Too long", ChatBridgeViewLogic.FormatPreviewRowStatus(warned, english: true));

        var errored = new ChatBridgeReplyItem("3", SampleUnit(), "ابدأ", "Missing {0}", "Glossary note", "");
        Assert.Equal(2, ChatBridgeViewLogic.GetPreviewRowStateRank(errored));
        Assert.Equal("Placeholder error · Missing {0}", ChatBridgeViewLogic.FormatPreviewRowStatus(errored, english: true));
        Assert.Equal("خطأ رموز: Missing {0}", ChatBridgeViewLogic.FormatPreviewRowStatus(errored, english: false));
    }

    [Fact]
    public void UnitFilterTagsBatchClampsAndDefaultModeBehaveConsistently()
    {
        Assert.Equal(ChatBridgeUnitFilter.PendingOnly, ChatBridgeViewLogic.ParseUnitFilterTag(null));
        Assert.Equal(ChatBridgeUnitFilter.DraftsForReview, ChatBridgeViewLogic.ParseUnitFilterTag("drafts"));
        Assert.Equal(ChatBridgeUnitFilter.AllUnits, ChatBridgeViewLogic.ParseUnitFilterTag("all"));
        Assert.Equal("pending", ChatBridgeViewLogic.UnitFilterToTag(ChatBridgeUnitFilter.PendingOnly));
        Assert.Equal("drafts", ChatBridgeViewLogic.UnitFilterToTag(ChatBridgeUnitFilter.DraftsForReview));
        Assert.Equal("all", ChatBridgeViewLogic.UnitFilterToTag(ChatBridgeUnitFilter.AllUnits));

        Assert.Equal(40, ChatBridgeViewLogic.ClampCopyPasteBatchSize("invalid"));
        Assert.Equal(1, ChatBridgeViewLogic.ClampCopyPasteBatchSize("0"));
        Assert.Equal(200, ChatBridgeViewLogic.ClampCopyPasteBatchSize("999"));
        Assert.Equal(150, ChatBridgeViewLogic.ClampPackBatchSize(null));
        Assert.Equal(20, ChatBridgeViewLogic.ClampPackBatchSize("5"));
        Assert.Equal(500, ChatBridgeViewLogic.ClampPackBatchSize("9999"));

        Assert.False(ChatBridgeViewLogic.ShouldDefaultToAgentPack(250));
        Assert.True(ChatBridgeViewLogic.ShouldDefaultToAgentPack(251));
    }

    [Fact]
    public void FilterLabelsAndZeroUnitsMessagesCoverEveryCase()
    {
        var counts = new ChatBridgeScopeCounts(Pending: 12, Drafts: 5, Approved: 3, Total: 20);
        var enLabels = ChatBridgeViewLogic.FormatFilterLabels(counts, english: true);
        Assert.Contains("12", enLabels.Pending);
        Assert.Contains("5", enLabels.Drafts);
        Assert.Contains("20", enLabels.All);

        Assert.Contains("processed for this session", ChatBridgeViewLogic.DescribeZeroUnits(counts, ChatBridgeUnitFilter.PendingOnly, totalSavedCount: 5, remainingCount: 0, english: true));
        Assert.Contains("Scan the project files", ChatBridgeViewLogic.DescribeZeroUnits(new(0, 0, 0, 0), ChatBridgeUnitFilter.PendingOnly, totalSavedCount: 0, remainingCount: 0, english: true));
        Assert.Contains("5 drafts", ChatBridgeViewLogic.DescribeZeroUnits(counts, ChatBridgeUnitFilter.PendingOnly, totalSavedCount: 0, remainingCount: 0, english: true));
        Assert.Contains("12 pending", ChatBridgeViewLogic.DescribeZeroUnits(counts, ChatBridgeUnitFilter.DraftsForReview, totalSavedCount: 0, remainingCount: 0, english: true));
        Assert.Contains("لا توجد نصوص مطابقة", ChatBridgeViewLogic.DescribeZeroUnits(counts, ChatBridgeUnitFilter.AllUnits, totalSavedCount: 0, remainingCount: 0, english: false));
    }

    [Fact]
    public void BatchAndAgentPackSummariesFormatCountsAccurately()
    {
        var batch = new ChatBridgeBatch(
            TotalPendingInScope: 120,
            EstimatedTotalBatches: 3,
            Section: "Chapter 1",
            Entries: [new ChatBridgeEntry("1", SampleUnit(), "Play", new(), "", 0)],
            RelevantGlossary: new Dictionary<string, string>(),
            PromptText: "{}",
            EstimatedPromptTokens: 450);

        string enBatch = ChatBridgeViewLogic.FormatCopyPasteBatchSummary(batch, totalSavedCount: 10, english: true);
        Assert.Contains("120", enBatch);
        Assert.Contains("Chapter 1", enBatch);
        Assert.Contains("Saved 10", enBatch);

        string arPack = ChatBridgeViewLogic.FormatAgentPackSummary(remainingCount: 301, packSize: 150, totalSavedCount: 4, zeroUnitsMessage: "empty", english: false);
        Assert.Contains("301", arPack);
        Assert.Contains("3 ملف دفعة", arPack);
        Assert.Equal("empty", ChatBridgeViewLogic.FormatAgentPackSummary(0, 150, 0, "empty", english: true));
    }

    [Fact]
    public void ParseAndPreviewStatusSelectAccurateBrushKeys()
    {
        var invalid = new ChatBridgeParseResult([], [], "Bad JSON");
        var invalidStatus = ChatBridgeViewLogic.FormatCopyPasteParseStatus(invalid, 5, english: true);
        Assert.Equal("DangerFg", invalidStatus.BrushKey);
        Assert.Equal("Bad JSON", invalidStatus.Text);

        var clean = new ChatBridgeParseResult([new ChatBridgeReplyItem("1", SampleUnit(), "ابدأ", "", "", "")], [], "");
        var cleanStatus = ChatBridgeViewLogic.FormatCopyPasteParseStatus(clean, 1, english: true);
        Assert.Equal("SuccessFg", cleanStatus.BrushKey);
        Assert.Contains("Ready to save 1 of 1", cleanStatus.Text);

        var warned = new ChatBridgeParseResult(
            [
                new ChatBridgeReplyItem("1", SampleUnit(), "ابدأ", "", "Glossary", ""),
                new ChatBridgeReplyItem("2", SampleUnit("u2"), "خروج", "Token err", "", "")
            ],
            ["3"],
            "");
        var warnedStatus = ChatBridgeViewLogic.FormatCopyPasteParseStatus(warned, 3, english: true);
        Assert.Equal("WarningFg", warnedStatus.BrushKey);
        Assert.Contains("Missing 1", warnedStatus.Text);
        Assert.Contains("Placeholder errors to skip · 1", warnedStatus.Text);
        Assert.Contains("Glossary or length notes · 1", warnedStatus.Text);

        var preview = new AgentPackImportPreview(
            PackDirectory: "pack",
            TotalBatchesInPack: 4,
            TranslatedBatchesFound: 3,
            MissingBatchFiles: 1,
            ReadyCount: 10,
            TokenErrorCount: 1,
            StaleOrAlreadyTranslatedCount: 2,
            GlossaryWarningCount: 1,
            LengthWarningCount: 1,
            ParseErrors: ["err1"],
            Items: [])
        {
            MissingEntriesByBatch = new Dictionary<int, int> { [2] = 3 }
        };
        var packStatus = ChatBridgeViewLogic.FormatAgentPackPreviewStatus(preview, english: true);
        Assert.Equal("WarningFg", packStatus.BrushKey);
        Assert.Contains("3/4", packStatus.Text);
        Assert.Contains("Batch 2 · 3", packStatus.Text);
        Assert.Contains("err1", packStatus.Text);
    }

    [Fact]
    public void ApprovedWarningAgentPromptAndApplyStatusesFormatCleanly()
    {
        var items = new[]
        {
            new ChatBridgeReplyItem("1", SampleUnit("u1", "approved"), "ابدأ", "", "", ""),
            new ChatBridgeReplyItem("2", SampleUnit("u2", "pending"), "خروج", "token", "", "")
        };

        Assert.Null(ChatBridgeViewLogic.BuildApprovedChangesWarning([items[1]], autoApprove: false, english: true));
        string? warn = ChatBridgeViewLogic.BuildApprovedChangesWarning(items, autoApprove: true, english: true);
        Assert.NotNull(warn);
        Assert.Contains("1 lines may be approved", warn);
        Assert.Contains("1 approved lines", warn);

        string prompt = ChatBridgeViewLogic.BuildAgentPackPrompt("pack-dir", english: true);
        Assert.Contains("INSTRUCTIONS.md", prompt);
        Assert.Contains("translated/", prompt);

        var cpStatus = ChatBridgeViewLogic.FormatCopyPasteApplyStatus(5, skippedStaleCount: 1, hasNextBatch: true, partial: true, english: true);
        Assert.Equal("WarningFg", cpStatus.BrushKey);
        Assert.Contains("Next batch ready to copy.", cpStatus.Text);
        Assert.Contains("Check skipped lines.", cpStatus.Text);
        Assert.Contains("Changed lines 1", cpStatus.Text);

        var packPreview = new AgentPackImportPreview("pack", 2, 1, 1, 4, 0, 0, 0, 0, [], [])
        {
            MissingEntriesByBatch = new Dictionary<int, int> { [1] = 2 }
        };
        var applyResult = new ChatBridgeApplyResult(4, 2, 1, 1, []);
        var packApply = ChatBridgeViewLogic.FormatAgentPackApplyStatus(packPreview, applyResult, partial: true, english: true);
        Assert.Equal("WarningFg", packApply.BrushKey);
        Assert.Contains("approved 2", packApply.Text);
        Assert.Contains("Missing lines 2", packApply.Text);
        Assert.Contains("1 batch files still untranslated", packApply.Text);
    }
}

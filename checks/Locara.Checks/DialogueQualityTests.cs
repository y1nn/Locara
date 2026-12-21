using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class DialogueQualityTests
{
    [Fact]
    public void PossibleOmissionRequiresHumanReview()
    {
        var row = Line("omission",
            "Take the lantern from the shelf before the storm arrives. Meet me at the dock by midnight.",
            "خذ المصباح.");
        var finding = Assert.Single(DialogueQuality.Examine([row]));
        Assert.Contains(finding.Issues, issue => issue.Kind == DialogueIssueKind.PossibleOmission && !issue.BlocksReview);
        Assert.Contains(finding.Issues, issue => issue.Kind == DialogueIssueKind.Length && !issue.BlocksReview);
        Assert.Null(finding.ProposedTarget);
    }

    [Fact]
    public void TargetFromAnotherSourceHasEvidenceButNoReplacement()
    {
        const string reused = "لقد أخفينا المفتاح تحت الحجارة قرب الميناء.";
        var correct = Line("origin", "We hid the key under the rocks near the port.", reused, "approved");
        var wrong = Line("recipient", "Tomorrow bring medical supplies through the mountains.", reused);
        var findings = DialogueQuality.Examine([correct, wrong]);
        var suspected = Assert.Single(findings, finding => finding.Unit.Id == wrong.Id);
        Assert.Contains(suspected.Issues, issue => issue.Kind == DialogueIssueKind.PossibleMisplacement &&
            issue.Evidence == correct.Source && !issue.BlocksReview);
        Assert.Contains(suspected.Issues, issue => issue.Kind == DialogueIssueKind.DuplicateTarget && !issue.BlocksReview);
        Assert.All(findings, finding => Assert.Null(finding.ProposedTarget));
    }

    [Theory]
    [InlineData("Mara: We should leave right now.", "يجب أن نرحل الآن.")]
    [InlineData("Ilan: I will take first watch.\nMara: Wake me before daybreak.",
        "إيلان: سأحرس أولاً.\nأيقظني قبل الفجر.")]
    public void ExplicitSpeakerLabelsCannotDisappear(string source, string target)
    {
        var finding = Assert.Single(DialogueQuality.Examine([Line("missing-speaker", source, target)]));
        Assert.Contains(finding.Issues, issue => issue.Kind == DialogueIssueKind.MissingSpeaker && issue.BlocksReview);
        Assert.Null(finding.ProposedTarget);
    }

    [Theory]
    [InlineData("We are ready.\n\nLet's leave.", "نحن جاهزون.\nهيا بنا.", "نحن جاهزون.\n\nهيا بنا.")]
    [InlineData("The gate is open.\nKeep moving.", "الباب مفتوح.\n \nواصل السير.", "الباب مفتوح.\nواصل السير.")]
    [InlineData("\nThe light is on.", "الضوء مضاء.", "\nالضوء مضاء.")]
    [InlineData("The path is clear.\r\n", "الطريق سالك.", "الطريق سالك.\r\n")]
    [InlineData("I see the harbor.\n\nWe can stop here.\nBring a lamp.",
        "أرى الميناء.\nيمكننا التوقف هنا.\n\nأحضر مصباحًا.", "أرى الميناء.\n\nيمكننا التوقف هنا.\nأحضر مصباحًا.")]
    public void BlankLineStructureCanBePreviewedWithoutChangingWords(string source, string target, string expected)
    {
        var row = Line("spacing", source, target);
        var finding = Assert.Single(DialogueQuality.Examine([row]));
        Assert.Contains(finding.Issues, issue => issue.Kind == DialogueIssueKind.BlankLines && issue.BlocksReview);
        Assert.Equal(expected, finding.ProposedTarget);
        Assert.Equal(target, row.Target);
    }

    [Fact]
    public void KnownSpeakerAliasesDetectOrderChanges()
    {
        var glossary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Mara"] = "مارا", ["Ilan"] = "إيلان" };
        var requested = Line("swap", "Mara: Ready?\nIlan: Let us go!",
            "إيلان: هيا بنا!\nمارا: هل أنت جاهز؟");
        var observed = Assert.Single(DialogueQuality.Examine([requested], glossary));
        Assert.Contains(observed.Issues, issue => issue.Kind == DialogueIssueKind.SpeakerOrder && issue.BlocksReview);
    }

    [Fact]
    public void ValidReflowLocalizedSpeakersSharedRepliesAndNativePunctuationDoNotTrigger()
    {
        var rows = new[]
        {
            Line("reflow", "The harbor is near.\nWe can stop there.\n\nStay close.",
                "الميناء قريب ويمكننا التوقف هناك.\r\n \r\nابق قريبًا."),
            Line("speakers", "Mara: Ready?\nIlan: Let us go!", "مارا： هل أنت جاهز؟\nإيلان: هيا بنا!"),
            Line("brief", "Fine.", "حسنًا."),
            Line("brief2", "Agreed.", "حسنًا."),
            Line("metadata", "Wait here.", "انتظر هنا."),
            Line("code", "Try USB-C on the left.", "جرّب USB-C على اليسار."),
            Line("equivalent", "Open the window in the cabin.", "افتح النافذة في المقصورة."),
            Line("equivalent2", "Open the window inside the cabin.", "افتح النافذة في المقصورة.")
        };
        rows[4].Context = "speaker=Mara";
        Assert.Empty(DialogueQuality.Examine(rows));
    }

    [Fact]
    public void PlaceholderAndTagErrorsAreStructuralAndOtherSignalsRemainAdvisory()
    {
        var rows = new[]
        {
            Line("token", "Carry {item} now!", "احمل هذا الآن."),
            Line("tag", "<b><i>Run</i></b>.", "<b><i>اركض</b></i>."),
            Line("copy", "Stay on this path.", "Stay on this path."),
            Line("advice", "Can you find the Lantern?", "هل يمكنك العثور على مصباح Bright Red قرب المدخل خلف البوابة؟")
        };
        var items = DialogueQuality.Examine(rows, new Dictionary<string, string> { ["Lantern"] = "الفانوس" })
            .ToDictionary(item => item.Unit.Id);
        Assert.Contains(items["token"].Issues, issue => issue.Kind == DialogueIssueKind.Placeholder && issue.BlocksReview);
        Assert.Contains(items["token"].Issues, issue => issue.Kind == DialogueIssueKind.Punctuation && !issue.BlocksReview);
        Assert.Contains(items["tag"].Issues, issue => issue.Kind == DialogueIssueKind.RichText && issue.BlocksReview);
        Assert.Contains(items["copy"].Issues, issue => issue.Kind == DialogueIssueKind.Untranslated && !issue.BlocksReview);
        foreach (var kind in new[] { DialogueIssueKind.Glossary, DialogueIssueKind.MixedDirection, DialogueIssueKind.Layout })
            Assert.Contains(items["advice"].Issues, issue => issue.Kind == kind && !issue.BlocksReview);
    }

    [Fact]
    public void FocusedApprovalExcludesBothStructureAndSemanticFindings()
    {
        using var ws = new TempWorkspace();
        using var store = CreateProject(ws,
            ("The gate is open.\nKeep moving.", "الباب مفتوح.\n\nواصل السير."),
            ("Can you see the door?", "هل ترى الباب."),
            ("Turn around.", "استدر."));
        var rows = store.Units(limit: -1).ToDictionary(row => row.Source);
        var reasons = WorkflowReview.Read(store).Reasons;
        Assert.True(reasons[rows["The gate is open.\nKeep moving."].Id].HasFlag(ReviewReason.DialogueStructure));
        Assert.True(reasons[rows["Can you see the door?"].Id].HasFlag(ReviewReason.DialogueMeaning));
        Assert.Equal(1, store.ApproveUnflaggedDrafts(default));
        Assert.Equal("Turn around.", Assert.Single(store.Units(status: "approved")).Source);
        Assert.Equal(2, store.Units(status: "translated").Count);
    }

    [Fact]
    public void AcceptUsesExplicitSelectionAndUndoRestoresImportedState()
    {
        using var ws = new TempWorkspace();
        using var store = CreateProject(ws,
            ("The gate is open.\nKeep moving.", "الباب مفتوح.\n\nواصل السير."),
            ("The coast is clear.\n\nLet's go.", "الساحل آمن.\nهيا بنا."));
        var original = store.Units(limit: -1)[0];
        store.Execute("UPDATE units SET status='imported' WHERE id=$id", ("$id", original.Id));
        using var reader = ProjectStore.OpenReadOnly(store.DirectoryPath);
        var session = DialogueReviewSession.Read(reader);
        var selected = Assert.Single(session.Items, item => item.Unit.Id == original.Id);
        selected.Unit.Target = "Changed UI copy";
        var edited = session.Accept(store, [original.Id, original.Id]);
        Assert.Equal(original.Id, Assert.Single(edited.ChangedIds));
        Assert.Equal(0, edited.Skipped);
        Assert.Equal(2, store.ReviewCounts()["review"]);
        Assert.Equal("translated", store.FindUnit(original.Id).Status);
        Assert.Equal(selected.ProposedTarget, store.FindUnit(original.Id).Target);
        var undone = session.Undo(store);
        Assert.Equal(original.Id, Assert.Single(undone.ChangedIds));
        var restored = store.FindUnit(original.Id);
        Assert.Equal(original.Target, restored.Target);
        Assert.Equal("imported", restored.Status);
        Assert.Equal(original.Revision + 2, restored.Revision);
        Assert.False(session.CanUndo);
    }

    [Fact]
    public void AcceptAndUndoSkipConcurrentChangesApprovalAndRescan()
    {
        using var ws = new TempWorkspace();
        using var store = CreateProject(ws,
            ("The gate is open.\nKeep moving.", "الباب مفتوح.\n\nواصل السير."),
            ("The coast is clear.\n\nLet's go.", "الساحل آمن.\nهيا بنا."));
        var rows = store.Units(limit: -1);
        var session = DialogueReviewSession.Read(store);
        using var other = new ProjectStore(store.DirectoryPath);
        var changed = other.FindUnit(rows[0].Id);
        changed.Target = "تعديل من المحرر.";
        other.Save(changed, approve: true);

        var result = session.Accept(store, rows.Select(row => row.Id));
        Assert.Equal(rows[1].Id, Assert.Single(result.ChangedIds));
        Assert.Equal(1, result.Skipped);
        Assert.Equal("approved", store.FindUnit(changed.Id).Status);
        Assert.Equal(changed.Target, store.FindUnit(changed.Id).Target);

        var later = other.FindUnit(rows[1].Id);
        later.Target = "مسودة أحدث في المشروع.";
        other.Save(later, approve: false);
        var undone = session.Undo(store);
        Assert.Empty(undone.ChangedIds);
        Assert.Equal(1, undone.Skipped);
        Assert.Equal(later.Target, store.FindUnit(later.Id).Target);

        later.Target = rows[1].Target;
        other.Save(later, approve: false);
        session = DialogueReviewSession.Read(store);
        Assert.NotNull(Assert.Single(session.Items, item => item.Unit.Id == later.Id).ProposedTarget);
        new ProjectSettings(other).TouchScanVersion();
        Assert.Equal(1, session.Accept(store, [later.Id]).Skipped);
        Assert.Equal(later.Target, store.FindUnit(later.Id).Target);
    }

    [Fact]
    public void ApprovedRowsAreReviewedWithoutProposalsAndMixedLineEndingsStayManual()
    {
        var approved = Line("approved", "Wait here.\nLook at the fire.", "انتظر هنا.\n\nانظر إلى النار.", "approved");
        var mixed = Line("mixed", "We can wait.\n\nCan we go now?\nBring the lamp.",
            "يمكننا الانتظار.\r\nهل يمكننا الذهاب الآن؟\nأحضر المصباح.");
        var items = DialogueQuality.Examine([approved, mixed]);
        Assert.Equal(2, items.Count);
        Assert.All(items, item =>
        {
            Assert.Contains(item.Issues, issue => issue.Kind == DialogueIssueKind.BlankLines && issue.BlocksReview);
            Assert.Null(item.ProposedTarget);
        });
    }

    [Fact]
    public void PendingWorkAndReorderedPlaceholdersStayOutOfFocusedReview()
    {
        using var ws = new TempWorkspace();
        using var store = CreateProject(ws,
            ("Please answer me.", ""),
            ("Tell {character} about {location}.", "أخبر عن {location} أمام {character}."));
        Assert.Empty(DialogueReviewSession.Read(store).Items);
        Assert.Empty(WorkflowReview.Read(store).Reasons);
        Assert.Equal(1, store.ApproveUnflaggedDrafts(default));
        Assert.Equal("Please answer me.", Assert.Single(store.Units(status: "pending")).Source);
    }

    private static Unit Line(string id, string source, string target, string status = "translated") =>
        new() { Id = id, Path = "dialogue.json", Locator = $"dialogue_{id}", Source = source, Target = target, Status = status };

    private static ProjectStore CreateProject(TempWorkspace ws, params (string Source, string Target)[] entries)
    {
        string file = ws.PathOf("dialogue.json");
        File.WriteAllText(file, JsonSerializer.Serialize(entries.Select((entry, i) => (Key: $"dialogue_line_{i}", entry.Source))
            .ToDictionary(entry => entry.Key, entry => entry.Source)));
        var store = ProjectStore.Create(ws.PathOf("project"), "Dialogue review trial", file);
        new ProjectService(store).Scan();
        var rows = store.Units(limit: -1).ToDictionary(row => row.Source);
        foreach (var (source, target) in entries)
        {
            var row = rows[source];
            row.Target = target;
            store.Save(row, false);
        }
        return store;
    }
}

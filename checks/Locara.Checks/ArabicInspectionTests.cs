using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class ArabicInspectionTests
{
    [Fact]
    public void LogicalAndPreShapedModesDescribeTheSameWrapping()
    {
        var row = Line("Find the access code.", "ابحث عن USB 42 بجانب الباب.");
        var logical = ArabicInspection.Inspect(row, 10, ArabicPreviewMode.Logical);
        var shaped = ArabicInspection.Inspect(row, 10, ArabicPreviewMode.PreShaped);

        Assert.True(logical.Findings.HasFlag(ArabicInspectionFinding.MixedScript));
        Assert.True(logical.Findings.HasFlag(ArabicInspectionFinding.UnwrappedOverflow));
        Assert.Multiple(
            () => Assert.Equal(logical.Preview.LineCount, shaped.Preview.LineCount),
            () => Assert.Equal(logical.Preview.MaxVisibleLineLength, shaped.Preview.MaxVisibleLineLength),
            () => Assert.Equal(logical.Original, shaped.Original),
            () => Assert.NotEqual(logical.Preview.RawEngineOutput, shaped.Preview.RawEngineOutput),
            () => Assert.Contains((int)'U', shaped.SampleCodePoints),
            () => Assert.Contains(shaped.SampleCodePoints, cp => cp is >= 0xFE70 and <= 0xFEFC));
    }

    [Fact]
    public void ReportsControlCodesTokensAndOverflowWithoutProposingEdits()
    {
        var row = Line("Open {door}?", "افتح \u202eالبابالبابالبابالباب?");
        var result = ArabicInspection.Inspect(row, 10, ArabicPreviewMode.Logical);

        Assert.True(result.Findings.HasFlag(ArabicInspectionFinding.DirectionControls));
        Assert.True(result.Findings.HasFlag(ArabicInspectionFinding.ProtectedTokens));
        Assert.True(result.Findings.HasFlag(ArabicInspectionFinding.WrappedOverflow));
        Assert.Null(ArabicInspection.ProposeRepair(row));

        row.Target = new string('ب', ArabicInspection.MaxTextLength + 1);
        Assert.Equal(ArabicInspectionFinding.LargeText, ArabicInspection.Inspect(row, 30, ArabicPreviewMode.Logical).Findings);
        Assert.Null(ArabicInspection.ProposeRepair(row));
    }

    [Theory]
    [InlineData("Open {الباب  الرئيسي} now?", "افتح  {الباب  الرئيسي} الآن?", "افتح  {الباب  الرئيسي} الآن؟", ArabicRepairKind.QuestionMark)]
    [InlineData("Open {الباب} now?", "افتح  الباب {الباب} الآن?", "افتح الباب {الباب} الآن؟",
        ArabicRepairKind.QuestionMark | ArabicRepairKind.RepeatedSpaces)]
    [InlineData("Open the door!", "افتح  الباب!", "افتح الباب!", ArabicRepairKind.RepeatedSpaces)]
    public void ProposalsPreserveTokensAndNeverMutateTheInput(string source, string target, string after, ArabicRepairKind kind)
    {
        var row = Line(source, target);
        var proposed = ArabicInspection.ProposeRepair(row);

        Assert.Equal(new ArabicRepairProposal(after, kind), proposed);
        Assert.Equal(target, row.Target);
        Assert.Equal(Tokens.Find(target), Tokens.Find(proposed!.Target));
    }

    [Theory]
    [InlineData("approved", "")]
    [InlineData("pending", "")]
    [InlineData("conflict", "")]
    [InlineData("skipped", "")]
    [InlineData("translated", "unresolved")]
    public void RepairProtectsNonDraftsAndExistingWarnings(string status, string warning)
    {
        var row = Line("Open the door?", "افتح  الباب?");
        row.Status = status;
        row.Warning = warning;
        Assert.Null(ArabicInspection.ProposeRepair(row));
    }

    [Fact]
    public void RepairHistoryPersistsAndUndoRestoresTheImportedDraft()
    {
        const string source = "Would you open the gate?";
        const string target = "هل  تفتح الباب?";
        const string repaired = "هل تفتح الباب؟";
        using var ws = new TempWorkspace();
        string projectPath;
        string rowId;
        Guid entryId;
        using (var project = CreateProject(ws, (source, target), ("Will you close the gate?", "هل  تغلق الباب?")))
        {
            projectPath = project.DirectoryPath;
            var row = project.Units(limit: -1).Single(unit => unit.Source == source);
            rowId = row.Id;
            project.Execute("UPDATE units SET status='imported' WHERE id=$id", ("$id", rowId));
            row = project.FindUnit(rowId);
            var browser = ArabicInspectionProject.Open(project);
            var proposal = Assert.IsType<ArabicRepairProposal>(ArabicInspection.ProposeRepair(row, browser.Engine));
            Assert.True(browser.Apply(project, row, proposal));
            Assert.Equal("translated", project.FindUnit(rowId).Status);
            Assert.Equal(repaired, project.FindUnit(rowId).Target);
            Assert.Equal("هل  تغلق الباب?", project.Units(limit: -1).Single(unit => unit.Id != rowId).Target);
            var item = Assert.Single(browser.ReadHistory(project));
            entryId = item.Id;
            Assert.Equal(target.Length, item.Before.RawCharacters);
            Assert.Equal(repaired.Length, item.After.RawCharacters);

            using var json = JsonDocument.Parse(project.Get(ArabicInspectionProject.HistoryKey));
            var values = json.RootElement[0].EnumerateObject()
                .Where(property => property.Value.ValueKind == JsonValueKind.String)
                .Select(property => property.Value.GetString()).ToArray();
            Assert.DoesNotContain(source, values);
            Assert.DoesNotContain(target, values);
            Assert.DoesNotContain(repaired, values);
            Assert.DoesNotContain(values, value => value?.Contains(projectPath, StringComparison.Ordinal) == true);
        }

        using var reopened = new ProjectStore(projectPath);
        var inspection = ArabicInspectionProject.Open(reopened);
        Assert.Equal(new ArabicRepairComparison(target, repaired, true), inspection.Compare(reopened, entryId));
        Assert.True(inspection.Undo(reopened, entryId));
        Assert.Equal(target, reopened.FindUnit(rowId).Target);
        Assert.Equal("imported", reopened.FindUnit(rowId).Status);
        Assert.False(inspection.Undo(reopened, entryId));
        Assert.NotNull(Assert.Single(inspection.ReadHistory(reopened)).UndoneAt);
        Assert.Equal(new ArabicRepairComparison(target, repaired, false), inspection.Compare(reopened, entryId));
    }

    [Fact]
    public void StaleProposalsAndLaterApprovalsCannotBeOverwritten()
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws, ("Can you see the door?", "هل  ترى الباب?"));
        var browser = ArabicInspectionProject.Open(project);
        var row = Assert.Single(browser.ReadPage(project, "", 0).Rows);
        var proposal = Assert.IsType<ArabicRepairProposal>(ArabicInspection.ProposeRepair(row, browser.Engine));
        using var writer = new ProjectStore(project.DirectoryPath);
        var current = writer.FindUnit(row.Id);
        current.Target = "هل  ترى المدخل?";
        writer.Save(current, false);
        Assert.False(browser.Apply(project, row, proposal));
        Assert.Empty(browser.ReadHistory(project));

        proposal = Assert.IsType<ArabicRepairProposal>(ArabicInspection.ProposeRepair(current, browser.Engine));
        Assert.False(browser.Apply(project, current, proposal with { Target = "نص مختلف" }));
        Assert.True(browser.Apply(project, current, proposal));
        var entry = Assert.Single(browser.ReadHistory(project));

        writer.Save(writer.FindUnit(row.Id), approve: true);
        Assert.Null(browser.Compare(project, entry.Id));
        Assert.False(browser.Undo(project, entry.Id));
        Assert.Equal("approved", project.FindUnit(row.Id).Status);
        Assert.Equal("هل ترى المدخل؟", project.FindUnit(row.Id).Target);
    }

    [Fact]
    public void ScopeChangesDisableWritesAndAnotherPackageDoesNotShowOldHistory()
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws, ("Can you see the door?", "هل  ترى الباب?"));
        var browser = ArabicInspectionProject.Open(project);
        var row = Assert.Single(browser.ReadPage(project, "", 0).Rows);
        var proposal = Assert.IsType<ArabicRepairProposal>(ArabicInspection.ProposeRepair(row, browser.Engine));
        Assert.True(browser.Apply(project, row, proposal));
        var entry = Assert.Single(browser.ReadHistory(project));
        var settings = new ProjectSettings(project);
        string package = settings.ScannedPackage;

        settings.ScannedPackage = "synthetic-other-package";
        Assert.Empty(browser.ReadPage(project, "", 0).Rows);
        Assert.False(browser.Undo(project, entry.Id));
        Assert.Empty(ArabicInspectionProject.Open(project).ReadHistory(project));

        settings.ScannedPackage = package;
        settings.TouchScanVersion();
        var later = ArabicInspectionProject.Open(project);
        Assert.Equal(entry, Assert.Single(later.ReadHistory(project)));
        Assert.Null(later.Compare(project, entry.Id));
        Assert.False(later.Undo(project, entry.Id));
        Assert.False(browser.Apply(project, row, proposal));
    }

    [Fact]
    public void ProjectHistoryIsBoundedAndRowPagingReachesTheRemainder()
    {
        using var ws = new TempWorkspace();
        int count = ArabicInspectionProject.HistoryLimit + 1;
        using var project = CreateProject(ws, Enumerable.Range(1, count)
            .Select(i => ($"Can you see the door numbered {i}?", $"هل ترى الباب رقم {i} هنا?")).ToArray());
        var browser = ArabicInspectionProject.Open(project);
        var first = browser.ReadPage(project, "", 0);
        var next = browser.ReadPage(project, "", ArabicInspectionProject.PageSize);
        Assert.True(first.HasNext);
        Assert.False(next.HasNext);
        Assert.Equal(count, first.Rows.Concat(next.Rows).Select(row => row.Id).Distinct().Count());
        foreach (var row in first.Rows.Concat(next.Rows))
        {
            var proposal = Assert.IsType<ArabicRepairProposal>(ArabicInspection.ProposeRepair(row, browser.Engine));
            Assert.True(browser.Apply(project, row, proposal));
        }

        var history = browser.ReadHistory(project);
        Assert.Equal(ArabicInspectionProject.HistoryLimit, history.Count);
        Assert.DoesNotContain(history, entry => entry.UnitId == first.Rows[0].Id);
    }

    private static Unit Line(string source, string target) =>
        new() { Source = source, Target = target, Status = "translated" };

    private static ProjectStore CreateProject(TempWorkspace ws, params (string Source, string Target)[] entries)
    {
        string file = ws.PathOf("dialogue.json");
        File.WriteAllText(file, JsonSerializer.Serialize(entries.Select((entry, i) => (Key: $"dialogue_line_{i}", entry.Source))
            .ToDictionary(entry => entry.Key, entry => entry.Source)));
        var store = ProjectStore.Create(ws.PathOf("project"), "Arabic preview trial", file);
        new ProjectService(store).Scan();
        var targets = entries.ToDictionary(entry => entry.Source, entry => entry.Target, StringComparer.Ordinal);
        foreach (var row in store.Units(limit: -1))
        {
            row.Target = targets[row.Source];
            store.Save(row, false);
        }
        return store;
    }
}

using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class UnrealDisplayGroupTests
{
    private static ProjectStore Create(TempWorkspace ws)
    {
        string source = ws.PathOf("source");
        Directory.CreateDirectory(source);
        var project = ProjectStore.Create(ws.PathOf("sample"), "Group tests", source);
        var settings = new ProjectSettings(project) { ScannedEngine = "unreal", ScannedSource = source, ScannedPackage = "core" };
        settings.TouchScanVersion();
        Add(project, "card", "", "\"We need help.\"", "\"نحتاج إلى المساعدة.\"");
        Add(project, "report", "Event.Report", "“We need help.”", "نحتاج إلى المساعدة.", table: true);
        Add(project, "line", "Line", "\"We need help.\"", "\"نحتاج إلى المساعدة.\"");
        Add(project, "speaker", "Story.Characters", "Taylor", "تايلر", table: true);
        Add(project, "preview", "SettingsSubtitlePreview", "Example", "مثال");
        Add(project, "control", "Characters", "Select", "اختر", key: "SelectButton");
        Add(project, "name", "", "Taylor", "تايلر");
        Add(project, "longer", "Labels", "Taylor returns", "عودة تايلر");
        return project;
    }

    private static void Add(ProjectStore project, string id, string ns, string source, string target,
        bool table = false, string? key = null)
    {
        string locator = table
            ? UnrealPakFormat.MakePakStringTableLocator("Text.uasset", UnrealStringTableFormat.MakeLocator(ns, key ?? id))
            : UnrealPakFormat.MakePakLocator("Text.locres", UnrealLocresFormat.MakeLocator(ns, key ?? id));
        project.Execute("""
            INSERT INTO units(id,path,locator,source,target,context,status)
            VALUES($id,'Content.pak',$locator,$source,$target,$context,'approved')
            """, ("$id", id), ("$locator", locator), ("$source", source), ("$target", target), ("$context", ns + " / " + id));
    }

    [Fact]
    public void GroupsIsolateDialoguePreviewAndSpeakerRowsEvenWhenTheTextIsIdentical()
    {
        using var ws = new TempWorkspace();
        using var project = Create(ws);
        var catalog = UnrealDisplayCatalog.Read(project);
        string[] Ids(UnrealTextGroup group) => catalog.Group(group).Select(r => r.Id).Order().ToArray();
        Assert.Equal(["card", "report"], Ids(UnrealTextGroup.Quoted));
        Assert.Equal(["line", "preview"], Ids(UnrealTextGroup.Dialogue));
        Assert.Equal(["speaker"], Ids(UnrealTextGroup.Speakers));
        Assert.Equal(["card", "control", "longer", "name", "report"], Ids(UnrealTextGroup.Other));
        Assert.Empty(Ids(UnrealTextGroup.Customized));
        Assert.Equal(["card", "speaker"], catalog.Group(UnrealTextGroup.EditorSelection,
            new HashSet<string> { "card", "speaker", "inactive" }).Select(r => r.Id).Order().ToArray());
        var other = catalog.Group(UnrealTextGroup.Other);
        Assert.Equal("name", other.Single(r => UnrealDisplayCatalog.Matches(r, null, "TAYLOR", true)).Id);
        Assert.Equal(2, other.Count(r => UnrealDisplayCatalog.Matches(r, null, "تايلر", false)));
        Assert.Equal("card", other.Single(r => UnrealDisplayCatalog.Matches(r, "", "help", false)).Id);
        Assert.Equal("report", other.Single(r => UnrealDisplayCatalog.Matches(r, "Event.Report", "", false)).Id);
    }

    [Theory]
    [InlineData(UnrealArabicDisplayOptions.ModeLogical, false)]
    [InlineData(UnrealArabicDisplayOptions.ModeLogical, true)]
    [InlineData(UnrealArabicDisplayOptions.ModeSubtitles, false)]
    [InlineData(UnrealArabicDisplayOptions.ModeSubtitles, true)]
    [InlineData(UnrealArabicDisplayOptions.ModeAll, true)]
    public void GroupOverridesNeverMutateUnselectedRowsOrSavedTranslations(string mode, bool anchor)
    {
        using var ws = new TempWorkspace();
        using var project = Create(ws);
        var settings = new ProjectSettings(project);
        var defaults = new UnrealArabicDisplayOptions(mode, anchor);
        settings.SaveUnrealDisplayOptions(defaults);
        var before = project.Units();
        var catalog = UnrealDisplayCatalog.Read(project);
        string[] ids = catalog.Group(UnrealTextGroup.Quoted).Select(r => r.Id).Append("name").ToArray();
        catalog.Apply(project, ids, UnrealDisplayMode.Shape);
        settings.SaveUnrealDisplayOptions(defaults);
        using var reopened = new ProjectStore(project.DirectoryPath);
        var saved = new ProjectSettings(reopened).ResolveUnrealDisplayOptions();
        Assert.False(saved.IsDefault);
        foreach (var unit in reopened.Units())
        {
            var original = before.Single(row => row.Id == unit.Id);
            Assert.Equal((original.Target, original.Status, original.Revision), (unit.Target, unit.Status, unit.Revision));
            Assert.Equal(ids.Contains(unit.Id) ? UnrealArabicDisplayOptions.ShapeUnrealText(unit.Target)
                : defaults.TransformUnit(unit, unit.Target), saved.TransformUnit(unit, unit.Target));
            Assert.Equal("English only", saved.TransformUnit(unit, "English only"));
        }
        Assert.Equal(3, UnrealDisplayCatalog.Read(reopened).Group(UnrealTextGroup.Customized).Count());
        catalog.Apply(project, ids, UnrealDisplayMode.Inherit);
        Assert.Equal(defaults, settings.ResolveUnrealDisplayOptions());
    }

    [Fact]
    public void OnlyAnExplicitOverrideCanChangeSpeakerTreatmentAndOtherOverridesAreRetained()
    {
        using var ws = new TempWorkspace();
        using var project = Create(ws);
        var settings = new ProjectSettings(project);
        settings.SaveUnrealDisplayOptions(new(UnrealArabicDisplayOptions.ModeSubtitles, true));
        settings.SetUnrealDisplayModes(["speaker"], UnrealDisplayMode.Logical);
        settings.SetUnrealDisplayModes(["control"], UnrealDisplayMode.AnchorLeft);
        var options = settings.ResolveUnrealDisplayOptions();
        var units = project.Units().ToDictionary(u => u.Id);
        Assert.Equal("تايلر", options.TransformUnit(units["speaker"], "تايلر"));
        const string rich = "<text style=\"Outline\">اختر\r\nهنا</>";
        const string marked = "<text style=\"Outline\">\u200E\u2067اختر\u2069\r\n\u200E\u2067هنا\u2069</>";
        Assert.Equal(marked, options.TransformUnit(units["control"], rich));
        Assert.Equal(marked, options.TransformUnit(units["control"], marked));
        settings.SetUnrealDisplayModes(["speaker"], UnrealDisplayMode.Inherit);
        Assert.Equal(UnrealDisplayMode.AnchorLeft, settings.ResolveUnrealDisplayOptions().ModeFor("control"));
        Assert.Equal(UnrealDisplayMode.Logical, options.ModeFor("speaker"));
    }

    [Fact]
    public void StaleOrInvalidSelectionsFailAtomicallyAndNeverCrossPackageOrSource()
    {
        using var ws = new TempWorkspace();
        using var project = Create(ws);
        var settings = new ProjectSettings(project);
        var catalog = UnrealDisplayCatalog.Read(project);
        catalog.Apply(project, ["name"], UnrealDisplayMode.Shape);
        settings.TouchScanVersion();
        Assert.Throws<InvalidOperationException>(() => catalog.Apply(project, ["name"], UnrealDisplayMode.Logical));
        Assert.Throws<InvalidOperationException>(() => settings.SetUnrealDisplayModes(["name", "missing"], UnrealDisplayMode.Inherit));
        Assert.Equal(UnrealDisplayMode.Shape, settings.ResolveUnrealDisplayOptions().ModeFor("name"));
        settings.ScannedPackage = "other";
        Assert.True(settings.ResolveUnrealDisplayOptions().IsDefault);
        settings.ScannedPackage = "core";
        string scope = settings.SourceScope;
        project.Set("source_scope", "second");
        Assert.True(settings.ResolveUnrealDisplayOptions().IsDefault);
        project.Set("source_scope", scope);
        project.Execute("UPDATE units SET active=0 WHERE id='name'");
        Assert.True(settings.ResolveUnrealDisplayOptions().IsDefault);
        project.Execute("UPDATE units SET active=1 WHERE id='name'");
        Assert.Equal(UnrealDisplayMode.Shape, settings.ResolveUnrealDisplayOptions().ModeFor("name"));
        settings.ScannedEngine = "unity";
        Assert.True(settings.ResolveUnrealDisplayOptions().IsDefault);
        Assert.Throws<InvalidOperationException>(() => settings.SetUnrealDisplayModes(["card"], UnrealDisplayMode.Shape));
        Assert.Throws<InvalidOperationException>(() => UnrealDisplayCatalog.Read(project));
    }

    [Fact]
    public void DetectionGroupsKeepManualExceptionsAndRespectProjectScope()
    {
        using var ws = new TempWorkspace();
        using var project = Create(ws);
        Add(project, "unconfirmed", "", "\"Is anyone there?\"", "هل هناك أحد؟");
        Add(project, "roster", "NpcRoster", "Taylor", "تايلر");
        Add(project, "tagged", "Dialogue", "Hello {Name}|ready?", "مرحبًا {Name}|هل أنت جاهز؟");
        var settings = new ProjectSettings(project);
        var baseline = new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeSubtitles, true);
        Assert.False(UnrealDisplayCatalog.Read(project).AutoDetectActive);
        settings.SaveUnrealDisplayOptions(baseline with { AutoDetect = true });
        using var reopened = new ProjectStore(project.DirectoryPath);
        var catalog = UnrealDisplayCatalog.Read(reopened);
        Assert.True(catalog.AutoDetectActive);
        Assert.Equal(["card", "report"], catalog.Group(UnrealTextGroup.DetectedCalls).Select(r => r.Id).Order().ToArray());
        Assert.Equal("roster", catalog.Group(UnrealTextGroup.DetectedSpeakers).Single().Id);
        Assert.Equal("name", catalog.Group(UnrealTextGroup.ReviewSpeakers).Single().Id);
        Assert.Equal("unconfirmed", catalog.Group(UnrealTextGroup.ReviewCalls).Single().Id);
        var units = reopened.Units();
        var enabled = settings.ResolveUnrealDisplayOptions();
        var before = enabled.WithDetections(units, [], default);
        foreach (var u in units)
            Assert.Equal(u.Id is "card" or "report" or "roster" ? UnrealArabicDisplayOptions.ShapeUnrealText(u.Target)
                : baseline.TransformUnit(u, u.Target), before.TransformUnit(u, u.Target));

        catalog.Apply(project, ["report"], UnrealDisplayMode.Logical);
        catalog.Apply(project, catalog.Group(UnrealTextGroup.ReviewSpeakers).Select(r => r.Id), UnrealDisplayMode.Shape);
        Assert.Empty(UnrealDisplayCatalog.Read(project).Group(UnrealTextGroup.ReviewSpeakers));
        var after = settings.ResolveUnrealDisplayOptions().WithDetections(units, [], default);
        var report = units.Single(u => u.Id == "report");
        var name = units.Single(u => u.Id == "name");
        Assert.Equal(report.Target, after.TransformUnit(report, report.Target));
        Assert.Equal(UnrealArabicDisplayOptions.ShapeUnrealText(name.Target), after.TransformUnit(name, name.Target));
        Assert.Equal(name.Target, project.Units().Single(u => u.Id == name.Id).Target);
        settings.ScannedPackage = "second";
        Assert.False(settings.ResolveUnrealDisplayOptions().AutoDetect);
        settings.ScannedPackage = "core";
        Assert.True(settings.ResolveUnrealDisplayOptions().AutoDetect);
        settings.ScannedEngine = "unity";
        Assert.False(settings.ResolveUnrealDisplayOptions().AutoDetect);
        Assert.Throws<InvalidOperationException>(() => settings.SaveUnrealDisplayOptions(enabled));
    }

    [Theory]
    [InlineData(UnrealArabicDisplayOptions.ModeLogical)]
    [InlineData(UnrealArabicDisplayOptions.ModeAll)]
    public void DetectionStaysDormantOutsideSubtitleMode(string mode)
    {
        using var ws = new TempWorkspace();
        using var project = Create(ws);
        var options = new UnrealArabicDisplayOptions(mode) { AutoDetect = true };
        Assert.Same(options, options.WithDetections(project.Units(), [], default));
        Assert.Null(options.DetectionMetadata);
    }

    [Fact]
    public void BulkSelectionSpansPagesAndCannotSilentlyIncludeFutureMatches()
    {
        using var ws = new TempWorkspace();
        using var project = Create(ws);
        project.Execute("""
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<1100)
            INSERT INTO units(id,path,locator,source,target)
            SELECT 'id' || i,'Extra.locres','locres:4:Text:' || i,'Sample','مثال' FROM n
            """);
        var catalog = UnrealDisplayCatalog.Read(project);
        var ids = catalog.Group(UnrealTextGroup.Other).Where(r => r.Table == "Text").Select(r => r.Id).ToArray();
        Assert.Equal(1100, ids.Length);
        catalog.Apply(project, ids, UnrealDisplayMode.Shape);
        Add(project, "new", "Text", "Sample", "مثال");
        var settings = new ProjectSettings(project);
        var first = settings.ResolveUnrealDisplayOptions();
        Assert.Equal(UnrealDisplayMode.Inherit, first.ModeFor("new"));
        Assert.Equal(1100, first.Overrides!.Count);
        catalog.Apply(project, ids, UnrealDisplayMode.Inherit);
        catalog.Apply(project, ids.Reverse(), UnrealDisplayMode.Shape);
        Assert.Equal(first.Overrides.Digest, settings.ResolveUnrealDisplayOptions().Overrides!.Digest);
    }
}

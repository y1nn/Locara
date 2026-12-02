using System.IO.Compression;
using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class PolicyConsistencyTests
{
    private const string EnglishPath = "locales/en/dialogue.json";
    private const string BrokenPath = "worldgen/broken_cluster.yaml";
    private const string Translation = "اثبتوا في مواقعكم!";

    [Fact]
    public void InactiveScanErrorDoesNotBlockQaPreviewOrBuild()
    {
        using var ws = new TempWorkspace();
        string game = ws.PathOf("game");
        WriteGameFile(game, EnglishPath, """{"hero_line":"Hold the line!"}""");
        WriteGameFile(game, BrokenPath, "menuOrder: 1\nmenuOrder: 2\n");

        using var store = ProjectStore.Create(ws.PathOf("project"), "Loose game", game);
        var service = new ProjectService(store);
        service.Scan();
        ApproveTranslation(store);

        Assert.False(service.HasBlockingScanErrors());
        var skipped = Assert.Single(service.ClassifyScanErrors().SkippedNonBlocking);
        Assert.Equal(BrokenPath, skipped.Path);
        var qa = PreBuildQaGate.Evaluate(store);
        Assert.Empty(qa.BlockingScanErrors);
        Assert.NotEqual(QaReadinessLevel.Blocked, qa.Level);

        var preview = service.Preview(final: true);
        Assert.Equal([EnglishPath], preview.ChangedFiles);
        var build = service.Build(ws.PathOf("output"), final: true, reviewed: preview);
        AssertBuiltTranslation(build);
    }

    [Fact]
    public void ActiveScanErrorBlocksBothQaAndBuild()
    {
        using var ws = new TempWorkspace();
        string game = ws.PathOf("game");
        WriteGameFile(game, EnglishPath, """{"hero_line":"Hold the line!"}""");

        using var store = ProjectStore.Create(ws.PathOf("project"), "Loose game", game);
        var service = new ProjectService(store);
        service.Scan();
        ApproveTranslation(store);
        var blocking = new Diagnostic(EnglishPath, "Unreadable active file");
        var skipped = new Diagnostic(BrokenPath, "Unreadable sidecar");
        new ProjectSettings(store).WriteScanErrors([blocking, skipped]);

        Assert.True(service.HasBlockingScanErrors());
        var classification = service.ClassifyScanErrors();
        Assert.Equal(blocking, Assert.Single(classification.Blocking));
        Assert.Equal(skipped, Assert.Single(classification.SkippedNonBlocking));
        var qa = PreBuildQaGate.Evaluate(store);
        Assert.Equal(QaReadinessLevel.Blocked, qa.Level);
        Assert.Contains(EnglishPath, Assert.Single(qa.BlockingScanErrors), StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => service.Preview(final: true));
        Assert.Throws<InvalidOperationException>(() => service.Build(ws.PathOf("output"), final: true));
    }

    [Fact]
    public void SourceSwitchClearsSavedSlotButRelocationKeepsIt()
    {
        using var ws = new TempWorkspace();
        string game = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        string relocatedGame = Directory.CreateDirectory(ws.PathOf("relocated")).FullName;
        string otherGame = Directory.CreateDirectory(ws.PathOf("other")).FullName;
        using var store = ProjectStore.Create(ws.PathOf("project"), "Loose game", game);
        var settings = new ProjectSettings(store) { TargetLanguageSlot = "de" };

        store.ChangeSource(game);
        Assert.Equal("de", settings.TargetLanguageSlot);
        store.ChangeSource(relocatedGame, relocated: true);
        Assert.Equal("de", settings.TargetLanguageSlot);
        store.ChangeSource(otherGame);
        Assert.Equal("", settings.TargetLanguageSlot);
    }

    [Fact]
    public void PackageSwitchClearsSavedSlotButReselectionKeepsIt()
    {
        using var ws = new TempWorkspace();
        string game = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        using (ZipFile.Open(Path.Combine(game, "first.zip"), ZipArchiveMode.Create)) { }
        using (ZipFile.Open(Path.Combine(game, "second.zip"), ZipArchiveMode.Create)) { }
        using var store = ProjectStore.Create(ws.PathOf("project"), "Packaged game", game);
        var service = new ProjectService(store);
        service.SelectPackage("first.zip");
        var settings = new ProjectSettings(store) { TargetLanguageSlot = "de" };

        service.SelectPackage("first.zip");
        Assert.Equal("de", settings.TargetLanguageSlot);
        service.SelectPackage("second.zip");
        Assert.Equal("", settings.TargetLanguageSlot);
    }

    [Fact]
    public void RemovedSiblingSlotFallsBackToOriginalInPreviewAndBuild()
    {
        using var ws = new TempWorkspace();
        string game = ws.PathOf("game");
        WriteGameFile(game, EnglishPath, """{"hero_line":"Hold the line!"}""");
        const string germanPath = "locales/de-DE/dialogue.json";
        WriteGameFile(game, germanPath, """{"hero_line":"Haltet die Stellung!"}""");

        using var store = ProjectStore.Create(ws.PathOf("project"), "Loose game", game);
        var service = new ProjectService(store);
        service.Scan();
        ApproveTranslation(store);
        var settings = new ProjectSettings(store) { TargetLanguageSlot = "de" };
        var available = service.ResolveTargetLanguageSlot();
        Assert.False(available.SavedSlotUnavailable);
        Assert.Equal("de-DE", available.EffectiveSlot.LocaleCode);

        File.Delete(Path.Combine(game, germanPath));
        var resolution = service.ResolveTargetLanguageSlot();
        Assert.True(resolution.EffectiveSlot.IsDefault);
        Assert.True(resolution.SavedSlotUnavailable);
        Assert.Equal("de", resolution.SavedSlot);
        Assert.Equal(TargetLanguageSlot.DefaultOriginal, Assert.Single(resolution.AvailableSlots));

        var preview = service.Preview(final: true);
        Assert.Equal([EnglishPath], preview.ChangedFiles);
        Assert.Empty(preview.SkippedUnroutableFiles);
        Assert.Contains("«de» غير متاحة", preview.Notice, StringComparison.Ordinal);
        var build = service.Build(ws.PathOf("output"), final: true, reviewed: preview);
        AssertBuiltTranslation(build);
        Assert.False(File.Exists(Path.Combine(build.Directory, "resources", germanPath)));
        Assert.Equal("de", settings.TargetLanguageSlot);
    }

    private static void WriteGameFile(string game, string path, string content)
    {
        string file = Path.Combine(game, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    private static void ApproveTranslation(ProjectStore store)
    {
        var unit = Assert.Single(store.Units(limit: -1));
        unit.Target = Translation;
        store.Save(unit, approve: true);
    }

    private static void AssertBuiltTranslation(BuildResult build)
    {
        Assert.Equal(1, build.Translations);
        string content = File.ReadAllText(Path.Combine(build.Directory, "resources", EnglishPath));
        using var json = JsonDocument.Parse(content);
        Assert.Equal(Translation, json.RootElement.GetProperty("hero_line").GetString());
    }
}

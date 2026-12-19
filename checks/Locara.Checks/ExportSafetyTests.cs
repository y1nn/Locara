using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class ExportSafetyTests
{
    private static Unit Example() => new() { Source = "Back", Target = "رجوع", Status = "approved" };
    private static XUnityExportResult Export(string folder, IEnumerable<Unit> rows, CancellationToken token = default) =>
        XUnityAutoTranslatorExporter.Export(folder, rows, ArabicFontCatalog.Resolve("builtin:amiri-regular"),
            new UnityArabicDisplayOptions(ShapeArabic: false), true, cancellation: token);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IncompleteXUnityExportIsNeverPublished(bool cancel)
    {
        using var ws = new TempWorkspace();
        using var stop = new CancellationTokenSource();
        IEnumerable<Unit> Rows()
        {
            yield return Example();
            if (!cancel) throw new IOException("fixture");
            stop.Cancel();
        }

        string dest = ws.PathOf("تجربة");
        if (cancel) Assert.Throws<OperationCanceledException>(() => Export(dest, Rows(), stop.Token));
        else Assert.Throws<IOException>(() => Export(dest, Rows()));
        Assert.Empty(Directory.GetFileSystemEntries(ws.Root));
    }

    [Fact]
    public void ReExportRestoresReplacedFilesAfterLateFailure()
    {
        using var ws = new TempWorkspace();
        string dest = ws.PathOf("output");
        var first = Export(dest, [Example()]);
        Assert.Equal(dest, first.OutputDirectory);
        Assert.True(File.Exists(first.ConfigFile));
        Assert.Contains("Back=رجوع", File.ReadAllText(first.TranslationFile));
        string external = Path.Combine(dest, "user.txt");
        File.WriteAllText(external, "keep");
        File.WriteAllText(first.TranslationFile, "old");
        string readme = Path.Combine(dest, "README_XUnity_Arabic.txt");
        File.Delete(readme);
        Directory.CreateDirectory(readme);
        Assert.ThrowsAny<IOException>(() => Export(dest, [Example()]));
        Assert.Equal("old", File.ReadAllText(first.TranslationFile));
        Assert.Empty(Directory.GetDirectories(ws.Root, ".locara-xunity-*"));
        Directory.Delete(readme);
        var second = Export(dest, [Example()]);
        Assert.Equal(first.TranslationFile, second.TranslationFile);
        Assert.Contains("Back=رجوع", File.ReadAllText(second.TranslationFile));
        Assert.Equal("keep", File.ReadAllText(external));
    }

    [Fact]
    public void ConflictingWorkspacesRemainIndependentAndDiscoverable()
    {
        using var ws = new TempWorkspace();
        string primary = Directory.CreateDirectory(ws.PathOf("Locara")).FullName;
        string legacy = Directory.CreateDirectory(ws.PathOf("Locara2")).FullName;
        string past = Path.Combine(legacy, "recent.json"), current = Path.Combine(primary, "recent.json");
        File.WriteAllText(past, """["old"]""");
        Assert.Equal(legacy, LocaraPaths.ResolveStudioDirectory(ws.Root));
        Assert.Null(LocaraPaths.PreviousProjectProfile(ws.Root));
        File.WriteAllText(current, "[]");
        Assert.Equal(primary, LocaraPaths.ResolveStudioDirectory(ws.Root));
        Assert.Equal(legacy, LocaraPaths.PreviousProjectProfile(ws.Root));
        Assert.Equal("[]", File.ReadAllText(current));
        Assert.Equal("""["old"]""", File.ReadAllText(past));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MemoryApprovalChecksExplicitContextAndExistingTranslations(bool changeContext)
    {
        using var ws = new TempWorkspace();
        string game = Directory.CreateDirectory(ws.PathOf("Game")).FullName;
        File.WriteAllText(Path.Combine(game, "ui.json"), """{"one":"Bank","two":"Bank"}""");
        using var store = ProjectStore.Create(ws.PathOf("project"), "fixture", game);
        new ProjectService(store).Scan();
        var rows = store.Units(limit: -1);
        if (changeContext)
            store.Execute("UPDATE units SET context=CASE WHEN id=$id THEN 'river' ELSE 'finance' END", ("$id", rows[0].Id));
        else
        {
            rows[1].Target = "ضفة";
            store.Save(rows[1], true);
        }
        using var tm = new SharedTranslationMemory(ws.PathOf("memory.db"));
        tm.RecordApproved([("Bank", "مصرف")], engine: "unity");
        var result = tm.PrefillProject(store, [store.FindUnit(rows[0].Id)], true);
        Assert.Equal(1, result.HeldForReview);
        Assert.Equal("translated", store.FindUnit(rows[0].Id).Status);
        Assert.Equal(changeContext ? "pending" : "approved", store.FindUnit(rows[1].Id).Status);
    }

    [Fact]
    public void DirectMemoryApprovalHoldsConflictsEvenOutsideSelectedScope()
    {
        using var ws = new TempWorkspace();
        string game = Directory.CreateDirectory(ws.PathOf("Game")).FullName;
        File.WriteAllText(Path.Combine(game, "ui.json"),
            """{"action":"Bank","count":"Get 10","back":"Back","label":"Play","item":"Shield"}""");
        File.WriteAllText(Path.Combine(game, "dialog.json"), """{"river":"Bank"}""");
        using var store = ProjectStore.Create(ws.PathOf("project"), "fixture", game);
        new ProjectService(store).Scan();
        using var tm = new SharedTranslationMemory(ws.PathOf("memory.db"));
        tm.RecordApproved([("Bank", "مصرف"), ("Get 10", "خذ 20"), ("Back", "رجوع"),
            ("Play", new string('س', 80)), ("Shield", "درع")], engine: "unity");
        var scoped = store.Units(limit: -1).Where(row => row.Path.EndsWith("ui.json", StringComparison.Ordinal)).ToArray();
        var result = tm.PrefillProject(store, scoped, true);
        Assert.Equal(5, result.MatchedUnits);
        Assert.Equal(3, result.HeldForReview);
        Assert.False(result.AutoApproved);
        foreach (var row in scoped)
            Assert.Equal(row.Source is "Back" or "Shield" ? "approved" : "translated", store.FindUnit(row.Id).Status);
        Assert.Single(store.Units(limit: -1, status: "pending"));
    }
}

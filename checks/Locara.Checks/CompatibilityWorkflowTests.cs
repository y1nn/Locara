using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class CompatibilityWorkflowTests
{
    [Fact]
    public void DiagnosticBuildIsPrivateAndLeavesDraftsAndOriginalsUntouched()
    {
        using var ws = new TempWorkspace();
        string game = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        string original = Path.Combine(game, "en.json");
        File.WriteAllText(original, """{"start":"Play now","msg":"<text style=\"Default\">We need help!</>","token":"Hello {player}"}""");
        byte[] before = File.ReadAllBytes(original);
        using var db = ProjectStore.Create(ws.PathOf("project"), "Demo", game, "generic");
        var service = new ProjectService(db);
        service.Scan();
        var draft = db.Units().Single(u => u.Source == "Play now");
        draft.Target = "ابدأ الآن";
        db.Save(draft, false);
        var rows = db.Units().Select(u => (u.Id, u.Revision, u.Status, u.Target)).ToArray();
        var samples = service.DiagnosticSamples();
        var rich = Assert.Single(samples, s => s.Group == DisplayGroup.RichText);
        Assert.StartsWith("<text style=\"Default\">", rich.Probe);
        Assert.EndsWith("</>", rich.Probe);
        Assert.DoesNotContain('\n', rich.Probe);
        Assert.DoesNotContain(samples, s => s.Source.Contains("{player}"));
        var result = service.BuildDiagnostic(ws.PathOf("اختبار"), samples.Select(s => s.Id).ToArray());
        Assert.Empty(result.Fonts);
        Assert.True(File.Exists(Path.Combine(result.Package.Directory, "Diagnostic.txt")));
        using var text = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(result.Package.Directory, "resources", "en.json")));
        Assert.Equal(rich.Probe, text.RootElement.GetProperty("msg").GetString());
        Assert.Equal("Hello {player}", text.RootElement.GetProperty("token").GetString());
        Assert.Equal(rows, db.Units().Select(u => (u.Id, u.Revision, u.Status, u.Target)).ToArray());
        Assert.Equal(before, File.ReadAllBytes(original));
        string copy = Directory.CreateDirectory(ws.PathOf("نسخة")).FullName;
        string copyFile = Path.Combine(copy, "en.json");
        File.WriteAllBytes(copyFile, before);
        var install = PackageInstaller.Install(db, result.Package.Directory, copy);
        Assert.Contains(DiagnosticFont.Marker, File.ReadAllText(copyFile));
        Assert.Equal(1, PackageInstaller.RestoreCopy(db, install.ReceiptDirectory, copy));
        Assert.Equal(before, File.ReadAllBytes(copyFile));
        service.Build(ws.PathOf("normal"));
        var regular = File.ReadAllText(ws.PathOf("normal", "resources", "en.json"));
        Assert.DoesNotContain(DiagnosticFont.Marker, regular);
        Assert.False(File.Exists(ws.PathOf("normal", "diagnostic.json")));
        Assert.Throws<InvalidOperationException>(() => service.BuildDiagnostic(ws.PathOf("bad"), ["unknown"]));
        Assert.False(Directory.Exists(ws.PathOf("bad")));
    }

    [Fact]
    public void UnrealMarkersAndPerFontOverridesStaySeparateFromNormalBuilds()
    {
        using var ws = new TempWorkspace();
        string paks = Directory.CreateDirectory(ws.PathOf("game", "Demo", "Content", "Paks")).FullName;
        string pak = Path.Combine(paks, "Demo-Windows.pak");
        byte[] text = UnrealLocresFormat.Write(new UnrealLocresFormat.LocresDocument(3, [
            new UnrealLocresFormat.LocresNamespace(10u, "UI", [new UnrealLocresFormat.LocresEntry(100u, "Start", 101u, "Play now")])
        ]));
        string face = "Demo/Content/Fonts/Subtitle.ttf", icon = "Demo/Content/Fonts/Icons.ttf";
        UnrealPakCodec.WritePatchPak(pak, "../../../", [
            new UnrealPakPatchFile("Demo/Content/Localization/Game/en/Game.locres", text),
            new UnrealPakPatchFile(face, new byte[128]), new UnrealPakPatchFile(icon, new byte[128])
        ], targetVersion: 11);
        using var db = ProjectStore.Create(ws.PathOf("project"), "Sample", ws.PathOf("game"));
        var service = new ProjectService(db);
        service.Scan();
        var unit = Assert.Single(db.Units());
        var result = service.BuildDiagnostic(ws.PathOf("diagnostic"), [unit.Id]);
        Assert.Equal(2, result.Fonts.Length);
        string copy = Directory.CreateDirectory(ws.PathOf("copy")).FullName;
        string copyPaks = Directory.CreateDirectory(Path.Combine(copy, "Demo", "Content", "Paks")).FullName;
        string copySource = Path.Combine(copyPaks, Path.GetFileName(pak));
        File.Copy(pak, copySource);
        var install = PackageInstaller.Install(db, result.Package.Directory, copy);
        Assert.Equal(2, Directory.GetFiles(copyPaks, "*.pak").Length);
        Assert.Equal(1, PackageInstaller.RestoreCopy(db, install.ReceiptDirectory, copy));
        Assert.Equal(copySource, Assert.Single(Directory.GetFiles(copyPaks, "*.pak")));
        Assert.Equal(File.ReadAllBytes(pak), File.ReadAllBytes(copySource));
        Assert.Equal(2, result.Fonts.Select(s => s.Number).Distinct().Count());
        var diagnostic = ReadPak(result.Package.Directory);
        foreach (var slot in result.Fonts)
            Assert.Equal(DiagnosticFont.Mark(ArabicFontCatalog.LoadBytes(ArabicFontCatalog.Resolve(DiagnosticFont.FontId)), slot.Number), diagnostic[slot.Resource]);
        byte[] locres = diagnostic.Single(x => x.Key.EndsWith(".locres", StringComparison.OrdinalIgnoreCase)).Value;
        Assert.Equal(Assert.Single(result.Samples).Probe, Assert.Single(UnrealLocresFormat.Instance.Extract(locres)).Source);
        unit.Target = "ابدأ اللعب";
        db.Save(unit, true);
        var preview = service.Preview();
        var groups = new DisplayGroups();
        groups.Fonts[DisplayGroup.Symbols] = DisplayGroups.Preserve;
        groups.Fonts[DisplayGroup.Subtitles] = "builtin:ibm-plex-medium";
        groups.Slots[face] = "builtin:amiri-bold";
        groups.Save(db);
        Assert.Throws<InvalidOperationException>(() => service.Build(ws.PathOf("old"), reviewed: preview));
        var release = service.Build(ws.PathOf("normal"), true);
        var output = ReadPak(release.Directory);
        Assert.DoesNotContain(icon, output.Keys);
        Assert.Equal(ArabicFontCatalog.ResolveForUnreal(ArabicFontCatalog.Resolve("builtin:amiri-bold")).Bytes, output[face]);
        Assert.False(File.Exists(Path.Combine(release.Directory, "Diagnostic.txt")));

        static Dictionary<string, byte[]> ReadPak(string root)
        {
            string overlay = Directory.GetFiles(root, "*.pak", SearchOption.AllDirectories).Single();
            var info = UnrealPakCodec.ReadIndex(overlay);
            return info.Entries.ToDictionary(e => e.Path, e => UnrealPakCodec.ReadEntryBytes(overlay, e, info.Version, info.CompressionMethods));
        }
    }

    [Fact]
    public void UnityGroupRuleAndFontSlotDoNotLeakIntoOtherRows()
    {
        using var ws = new TempWorkspace();
        string game = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        string data = Directory.CreateDirectory(Path.Combine(game, "Demo_Data")).FullName;
        File.WriteAllBytes(Path.Combine(data, "globalgamemanagers"), new byte[64]);
        string resources = Directory.CreateDirectory(Path.Combine(data, "StreamingAssets")).FullName;
        File.WriteAllBytes(Path.Combine(resources, "Menu.ttf"), new byte[32]);
        File.WriteAllText(Path.Combine(resources, "en.json"), """{"subtitle":"A line of text","start":"Play now"}""");
        using var db = ProjectStore.Create(ws.PathOf("project"), "Sample", game);
        var service = new ProjectService(db);
        service.Scan();
        Assert.Equal("unity", new ProjectSettings(db).ScannedEngine);
        var rows = db.Units();
        Assert.Equal(2, rows.Count);
        var test = service.BuildDiagnostic(ws.PathOf("test"), service.DiagnosticSamples().Select(s => s.Id).ToArray());
        var slot = Assert.Single(test.Fonts);
        Assert.Equal(DisplayGroup.Interface, slot.Group);
        var groups = new DisplayGroups();
        groups.Slots[slot.Resource] = DisplayGroups.Preserve;
        groups.Text[DisplayGroup.Subtitles] = UnrealDisplayMode.Logical;
        groups.Save(db);
        foreach (var row in rows) { row.Target = "عربية"; db.Save(row, true); }
        var normal = service.Build(ws.PathOf("normal"), true);
        Assert.False(File.Exists(Path.Combine(normal.Directory, "resources", slot.Resource)));
        using var json = JsonDocument.Parse(File.ReadAllBytes(Directory.GetFiles(Path.Combine(normal.Directory, "resources"), "en.json", SearchOption.AllDirectories).Single()));
        Assert.Equal("عربية", json.RootElement.GetProperty("subtitle").GetString());
        Assert.Equal(ArabicTextEngine.Shape("عربية"), json.RootElement.GetProperty("start").GetString());
    }

    [Theory]
    [InlineData("UI/Fonts/Icons.ttf", DisplayGroup.Symbols)]
    [InlineData("Dialogue-Bold.ufont", DisplayGroup.Dialogue)]
    [InlineData("Fonts/UI/Heading.ttf", DisplayGroup.Interface)]
    [InlineData("Fonts/Roboto_Mono.ufont", DisplayGroup.Interface)]
    [InlineData("Fonts/Caption.ttf", DisplayGroup.Subtitles)]
    public void ClassifiesExposedFontResources(string name, DisplayGroup expected) =>
        Assert.Equal(expected, DisplayGroups.ClassifyFont(name));

    [Fact]
    public void ClassifiesRichAndAnimatedWithoutUsingGameNames()
    {
        Assert.Equal(DisplayGroup.Animated, DisplayGroups.ClassifyText(new Unit { Context = "Title.TypewriterLabel" }, "unity"));
        Assert.Equal(DisplayGroup.Animated, DisplayGroups.ClassifyText(new Unit { Locator = "Widget.LBLPrint" }, "unreal"));
        Assert.Equal(DisplayGroup.RichText, DisplayGroups.ClassifyText(new Unit { Source = "<b>Rich</b>" }, "godot"));
        Assert.Equal(DisplayGroup.Subtitles, DisplayGroups.ClassifyText(new Unit { Context = "Subtitles" }, "generic"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ArchiveProbePreservesOtherResourcesAndNeverChangesInput(bool godot)
    {
        using var ws = new TempWorkspace();
        string source = ws.PathOf(godot ? "dialogue.pck" : "strings.zip");
        IContainerAdapter codec = godot ? new PckContainer() : new ZipContainer();
        byte[] binary = [2, 4, 9];
        var resources = new List<Resource> { new("localization/en/ui.json", """{"start":"Play Game"}"""u8.ToArray()),
            new("extra.bin", binary) };
        if (godot) resources.Add(new("project.binary", "ECFG"u8.ToArray()));
        codec.Write(source, resources, null, default);
        byte[] before = File.ReadAllBytes(source);
        using var db = ProjectStore.Create(ws.PathOf("project"), "Demo", source);
        var service = new ProjectService(db);
        service.Scan();
        if (godot) Assert.Equal("godot", new ProjectSettings(db).ScannedEngine);
        var sample = Assert.Single(service.DiagnosticSamples());
        var build = service.BuildDiagnostic(ws.PathOf("out"), [sample.Id]);
        string output = Directory.GetFiles(build.Package.Directory, "*" + Path.GetExtension(source), SearchOption.AllDirectories).Single();
        var result = codec.Read(output, null, default);
        Assert.Equal(binary, result.Single(r => r.Path.EndsWith("extra.bin", StringComparison.Ordinal)).Bytes);
        var data = result.Single(r => r.Path.EndsWith("ui.json", StringComparison.Ordinal));
        using var document = JsonDocument.Parse(data.Bytes);
        Assert.Equal(sample.Probe, document.RootElement.GetProperty("start").GetString());
        Assert.Equal(before, File.ReadAllBytes(source));
    }

    [Fact]
    public void AutomaticBaselineNeverHidesAnUpdateOrConfusesAnotherProject()
    {
        using var ws = new TempWorkspace();
        string game = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        string exe = Path.Combine(game, "Test.exe");
        File.WriteAllText(exe, "normal");
        File.WriteAllText(Path.Combine(game, "en.json"), """{"start":"Play now"}""");
        using var db = ProjectStore.Create(ws.PathOf("db"), "Demo", game, "generic");
        new ProjectService(db).Scan();
        UnrealReport Read() => Assert.IsType<UnrealReport>(UnrealCompatibility.Read(db, default, false));
        UnrealCompatibility.RecordInitial(db, Read());
        File.WriteAllText(exe, "new TypewriterText");
        UnrealCompatibility.RecordInitial(db, Read());
        Assert.True(Read().Changed);
        Assert.Contains("TypewriterText", Read().Signals);
        UnrealCompatibility.Remember(db, Read());
        Assert.False(Read().Changed);
    }
}

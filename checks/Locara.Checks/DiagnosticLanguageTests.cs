using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class DiagnosticLanguageTests
{
    [Fact]
    public void ExplicitLanguageOverridesSavedLanguageForOneDiagnosticBuild()
    {
        using var ws = new TempWorkspace();
        string game = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        const string english = """{"start":"Play now"}""";
        const string german = """{"start":"Spielen"}""";
        File.WriteAllText(Path.Combine(game, "en.json"), english);
        File.WriteAllText(Path.Combine(game, "de.json"), german);
        using var db = ProjectStore.Create(ws.PathOf("project"), "Demo", game, "generic");
        var service = new ProjectService(db);
        service.Scan();
        var settings = new ProjectSettings(db) { TargetLanguageSlot = "de" };

        var result = service.BuildDiagnostic(ws.PathOf("saved"));
        string selectedFile = ws.PathOf("saved", "resources", "de.json");
        using var json = JsonDocument.Parse(File.ReadAllText(selectedFile));
        Assert.Equal(Assert.Single(result.Samples).Probe, json.RootElement.GetProperty("start").GetString());
        Assert.False(File.Exists(ws.PathOf("saved", "resources", "en.json")));
        Assert.Equal("de", result.TargetLanguageSlot);
        using var metadata = JsonDocument.Parse(File.ReadAllText(ws.PathOf("saved", "diagnostic.json")));
        Assert.Equal("de", metadata.RootElement.GetProperty("targetLanguageSlot").GetString());
        Assert.Contains("Diagnostic language: de", File.ReadAllText(ws.PathOf("saved", "Diagnostic.txt")));

        var original = service.BuildDiagnostic(ws.PathOf("original"), targetLanguageSlot: "");
        Assert.Equal("", original.TargetLanguageSlot);
        Assert.True(File.Exists(ws.PathOf("original", "resources", "en.json")));
        Assert.False(File.Exists(ws.PathOf("original", "resources", "de.json")));
        Assert.Equal("de", settings.TargetLanguageSlot);
        Assert.Equal(english, File.ReadAllText(Path.Combine(game, "en.json")));
        Assert.Equal(german, File.ReadAllText(Path.Combine(game, "de.json")));

        settings.TargetLanguageSlot = "";
        var legacy = service.BuildDiagnostic(ws.PathOf("legacy"));
        Assert.Equal("", legacy.TargetLanguageSlot);
    }

    [Fact]
    public void StaleLanguageAndPartialDeliveryDoNotProduceADiagnosticPackage()
    {
        using var ws = new TempWorkspace();
        string game = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        File.WriteAllText(Path.Combine(game, "en.json"), """{"start":"Play now"}""");
        File.WriteAllText(Path.Combine(game, "de.json"), """{"start":"Spielen"}""");
        File.WriteAllText(Path.Combine(game, "shared.json"), """{"message":"<text>We need help!</text>"}""");
        using var db = ProjectStore.Create(ws.PathOf("project"), "Demo", game, "generic");
        var service = new ProjectService(db);
        service.Scan();
        Assert.Contains(service.DiagnosticSamples(), sample => sample.Group == DisplayGroup.RichText);
        var settings = new ProjectSettings(db) { TargetLanguageSlot = "es" };

        Assert.Throws<InvalidOperationException>(() => service.BuildDiagnostic(ws.PathOf("stale")));
        Assert.False(Directory.Exists(ws.PathOf("stale")));
        Assert.Throws<InvalidOperationException>(() => service.BuildDiagnostic(ws.PathOf("partial"), targetLanguageSlot: "de"));
        Assert.False(Directory.Exists(ws.PathOf("partial")));
        Assert.Equal("es", settings.TargetLanguageSlot);
    }

    [Fact]
    public void NamedPakDiagnosticShipsOnlyTheTargetLocres()
    {
        using var ws = new TempWorkspace();
        string paks = Directory.CreateDirectory(ws.PathOf("game", "Demo", "Content", "Paks")).FullName;
        string pak = Path.Combine(paks, "Demo-Windows.pak");
        const string englishPath = "Demo/Content/Localization/Game/en/Game.locres";
        const string germanPath = "Demo/Content/Localization/Game/de/Game.locres";
        static byte[] Locres(string value) => UnrealLocresFormat.Write(new UnrealLocresFormat.LocresDocument(3, [
            new UnrealLocresFormat.LocresNamespace(10u, "UI", [new UnrealLocresFormat.LocresEntry(100u, "Start", 101u, value)])
        ]));
        UnrealPakCodec.WritePatchPak(pak, "../../../", [
            new UnrealPakPatchFile(englishPath, Locres("Play now")),
            new UnrealPakPatchFile(germanPath, Locres("Spielen"))
        ], targetVersion: 11);
        byte[] sourceBytes = File.ReadAllBytes(pak);
        using var db = ProjectStore.Create(ws.PathOf("project"), "Demo", ws.PathOf("game"));
        var service = new ProjectService(db);
        service.Scan();

        var result = service.BuildDiagnostic(ws.PathOf("out"), targetLanguageSlot: "de");
        string overlay = Assert.Single(Directory.GetFiles(Path.Combine(result.Package.Directory, "resources"), "*.pak",
            SearchOption.AllDirectories));
        var index = UnrealPakCodec.ReadIndex(overlay);
        var entry = Assert.Single(index.Entries);
        Assert.Equal(germanPath, entry.Path);
        var bytes = UnrealPakCodec.ReadEntryBytes(overlay, entry, index.Version, index.CompressionMethods);
        Assert.Equal(Assert.Single(result.Samples).Probe, Assert.Single(UnrealLocresFormat.Instance.Extract(bytes)).Source);
        Assert.Equal(sourceBytes, File.ReadAllBytes(pak));
    }

    [Fact]
    public void NamedArchiveDiagnosticKeepsTheOriginalLocaleEntry()
    {
        using var ws = new TempWorkspace();
        string game = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        string archive = Path.Combine(game, "texts.zip");
        const string english = """{"start":"Play now"}""";
        using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var entry = new StreamWriter(zip.CreateEntry("en.json").Open())) entry.Write(english);
            using (var entry = new StreamWriter(zip.CreateEntry("de.json").Open())) entry.Write("""{"start":"Spielen"}""");
        }
        byte[] sourceBytes = File.ReadAllBytes(archive);
        using var db = ProjectStore.Create(ws.PathOf("project"), "Demo", game, "generic");
        var service = new ProjectService(db);
        service.SelectPackage("texts.zip");
        service.Scan();

        var result = service.BuildDiagnostic(ws.PathOf("out"), targetLanguageSlot: "de");
        string packaged = Assert.Single(Directory.GetFiles(result.Package.Directory, "*.zip", SearchOption.AllDirectories));
        using var output = System.IO.Compression.ZipFile.OpenRead(packaged);
        using var original = new StreamReader(output.GetEntry("en.json")!.Open());
        using var translated = JsonDocument.Parse(output.GetEntry("de.json")!.Open());
        Assert.Equal(english, original.ReadToEnd());
        Assert.Equal(Assert.Single(result.Samples).Probe, translated.RootElement.GetProperty("start").GetString());
        Assert.Equal(sourceBytes, File.ReadAllBytes(archive));
    }
}

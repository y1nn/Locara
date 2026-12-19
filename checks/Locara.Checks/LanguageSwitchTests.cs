using System.Text;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class LanguageSwitchTests
{
    [Fact]
    public void StudioSwitchPreservesOtherFilesAndRejectsChangedOrMissingChoices()
    {
        using var ws = new TempWorkspace();
        string FileFor(string language) => ws.PathOf("game", "locales", language, "ui.json");
        var originals = new Dictionary<string, string> { ["en"] = "Back", ["fr"] = "Retour", ["de"] = "Zurück" };
        foreach (var (language, text) in originals)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileFor(language))!);
            File.WriteAllText(FileFor(language), "{\"back\":\"" + text + "\"}");
        }
        var hashes = originals.Keys.ToDictionary(language => language, language => PackageInstaller.FileHash(FileFor(language)));
        string game = ws.PathOf("game");
        using var store = ProjectStore.Create(ws.PathOf("project"), "Demo", game, "generic");
        new ProjectService(store).Scan();
        var unit = Assert.Single(store.Units());
        unit.Target = "رجوع";
        store.Save(unit, true);
        var settings = new ProjectSettings(store);
        void Verify(string locale)
        {
            using var reopened = new ProjectStore(store.DirectoryPath);
            Assert.Equal(locale, PackageInstaller.GetInPlaceStatus(reopened)?.InstalledLocale);
            foreach (var item in hashes)
                Assert.Equal(item.Key != (locale == "" ? "en" : locale), item.Value == PackageInstaller.FileHash(FileFor(item.Key)));
        }
        PackageInstaller.DeployInPlace(store, ws.PathOf("first"));
        Verify("");
        settings.TargetLanguageSlot = "fr";
        Verify("");
        Assert.True(PackageInstaller.DeployReviewedInPlace(store, ws.PathOf("second"), game, [], null, default, "fr").UpdatedExisting);
        Verify("fr");
        settings.TargetLanguageSlot = "de";
        Assert.Throws<InvalidOperationException>(() =>
            PackageInstaller.DeployReviewedInPlace(store, ws.PathOf("changed"), game, [], null, default, "fr"));
        Verify("fr");
        settings.TargetLanguageSlot = "es";
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.DeployInPlace(store, ws.PathOf("missing")));
        Verify("fr");
        settings.TargetLanguageSlot = "de";
        PackageInstaller.DeployInPlace(store, ws.PathOf("third"));
        Verify("de");
        settings.TargetLanguageSlot = "";
        PackageInstaller.DeployInPlace(store, ws.PathOf("fourth"));
        Verify("");
        Assert.Equal(1, PackageInstaller.RestoreInPlace(store));
        foreach (var item in hashes) Assert.Equal(item.Value, PackageInstaller.FileHash(FileFor(item.Key)));
    }

    [Fact]
    public void UnrealSwitchReplacesTheSameOverlayAndLeavesTheOriginalPakIntact()
    {
        using var ws = new TempWorkspace();
        string paks = Directory.CreateDirectory(ws.PathOf("game", "Demo", "Content", "Paks")).FullName;
        string original = Path.Combine(paks, "Demo-Windows.pak");
        byte[] source = UnrealLocresFormat.Write(new UnrealLocresFormat.LocresDocument(3, [
            new UnrealLocresFormat.LocresNamespace(10u, "UI", [new UnrealLocresFormat.LocresEntry(100u, "Exit", 101u, "Exit")])
        ]));
        UnrealPakCodec.WritePatchPak(original, "../../../", [
            new UnrealPakPatchFile("Demo/Content/Localization/Game/en/Game.locres", source),
            new UnrealPakPatchFile("Demo/Content/Localization/Game/fr/Game.locres", source)
        ], targetVersion: 11);
        string before = PackageInstaller.FileHash(original);
        using var store = ProjectStore.Create(ws.PathOf("project"), "Synthetic", ws.PathOf("game"));
        new ProjectService(store).Scan();
        var unit = Assert.Single(store.Units());
        unit.Target = "خروج";
        store.Save(unit, true);
        string? previous = null;
        foreach (string code in new[] { "fr", "" })
        {
            new ProjectSettings(store).TargetLanguageSlot = code;
            PackageInstaller.DeployInPlace(store, ws.PathOf("out-" + code));
            Assert.Equal(code, PackageInstaller.GetInPlaceStatus(store)?.InstalledLocale);
            var overlay = Assert.Single(Directory.GetFiles(paks, "*.pak"), path => path != original);
            if (previous != null) Assert.Equal(previous, overlay);
            previous = overlay;
            var index = UnrealPakCodec.ReadIndex(overlay);
            var file = Assert.Single(index.Entries, x => x.Path.EndsWith(".locres", StringComparison.OrdinalIgnoreCase));
            Assert.EndsWith(code == "fr" ? "/fr/Game.locres" : "/en/Game.locres", file.Path, StringComparison.Ordinal);
            byte[] data = UnrealPakCodec.ReadEntryBytes(overlay, file, index.Version, index.CompressionMethods);
            Assert.Contains("خروج", Encoding.Unicode.GetString(data) + Encoding.Unicode.GetString(data, 1, data.Length - 1));
        }
        PackageInstaller.RestoreInPlace(store);
        Assert.False(File.Exists(previous));
        Assert.Equal(before, PackageInstaller.FileHash(original));
    }
}

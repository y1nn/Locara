using System.Text;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class ScanCoverageTests
{
    [Fact]
    public void MixedFolderSeparatesSavedSelectionFreshKeysFailuresAndUnknowns()
    {
        using var ws = new TempWorkspace();
        string root = Directory.CreateDirectory(ws.PathOf("source")).FullName;
        string english = Path.Combine(root, "en.json");
        File.WriteAllText(english, """{"start":"Start the journey.","stop":"End the journey."}""");
        File.WriteAllText(Path.Combine(root, "de.json"), """{"start":"Die Reise beginnen."}""");
        File.WriteAllText(Path.Combine(root, "damaged.json"), "{");
        File.WriteAllText(Path.Combine(root, "content.bin"), "An opaque format");
        File.WriteAllText(Path.Combine(root, "steam_appid.txt"), "42");
        File.WriteAllText(Path.Combine(root, "repeated.csv"), "key,English\nsame,Open the door.\nsame,Close the door.\n");
        using var project = ProjectStore.Create(ws.PathOf("project"), "Synthetic coverage", root, "generic");
        var service = new ProjectService(project);
        service.Scan();
        service.SetFileIncluded("de.json", false);
        var settings = new ProjectSettings(project);
        string previousScan = settings.ScanVersion;

        File.WriteAllText(english, """{"start":"Start the journey.","stop":"Return tomorrow.","help":"Read the guide."}""");

        using var readOnly = ProjectStore.OpenReadOnly(project.DirectoryPath);
        var coverage = new ProjectService(readOnly);
        var quick = coverage.InspectScanCoverage(ScanCoverageMode.Quick);
        Assert.True(quick.HasSavedScan);
        Assert.All(quick.Resources, row => Assert.False(row.Inspected));
        Assert.Equal(2, quick.Resources.Single(row => row.Path == "en.json").Keys.Count);

        var deep = coverage.InspectScanCoverage(ScanCoverageMode.Deep);
        var freshEnglish = deep.Resources.Single(row => row.Path == "en.json");
        Assert.Equal("en", freshEnglish.Language);
        Assert.Equal(1, freshEnglish.Keys.Count(key => key.Reason == ScanCoverageReason.SavedSelection));
        Assert.Equal(2, freshEnglish.Keys.Count(key => key.Reason == ScanCoverageReason.NoSavedDecision));
        Assert.Equal(ScanCoverageReason.ExplicitExclusion, deep.Resources.Single(row => row.Path == "de.json").Reason);
        Assert.Equal(ScanCoverageReason.Unreadable, deep.Resources.Single(row => row.Path == "damaged.json").Reason);
        Assert.Equal(ScanCoverageReason.UnknownFormat, deep.Resources.Single(row => row.Path == "content.bin").Reason);
        Assert.Equal(ScanCoverageReason.EngineMetadata, deep.Resources.Single(row => row.Path == "steam_appid.txt").Reason);
        Assert.Equal(ScanCoverageReason.Duplicate, deep.Resources.Single(row => row.Path == "repeated.csv").Reason);
        Assert.Equal(previousScan, settings.ScanVersion);
    }

    [Fact]
    public void MultiplePackagesCanBeInspectedWithoutSwitchingTheSavedProjectPackage()
    {
        using var ws = new TempWorkspace();
        string root = Directory.CreateDirectory(ws.PathOf("source")).FullName;
        var zip = new ZipContainer();
        zip.Write(Path.Combine(root, "a.zip"), [new("en.json", Encoding.UTF8.GetBytes("""{"start":"Start the journey."}"""))], null, default);
        zip.Write(Path.Combine(root, "b.zip"), [new("fr.json", Encoding.UTF8.GetBytes("""{"start":"Commencer le voyage."}"""))], null, default);
        using var project = ProjectStore.Create(ws.PathOf("project"), "Synthetic packages", root, "generic");
        var service = new ProjectService(project);
        service.SelectPackage("a.zip");
        service.Scan();

        using var readOnly = ProjectStore.OpenReadOnly(project.DirectoryPath);
        var coverage = new ProjectService(readOnly);
        var quick = coverage.InspectScanCoverage(ScanCoverageMode.Quick);
        Assert.Equal("a.zip", quick.Scope);
        Assert.Equal(new[] { "a.zip", "b.zip" }, quick.Packages.Select(package => package.Path));
        Assert.True(quick.HasSavedScan);
        Assert.Equal(ScanCoverageReason.SavedSelection, Assert.Single(Assert.Single(quick.Resources).Keys).Reason);

        var deep = coverage.InspectScanCoverage(ScanCoverageMode.Deep, scopePackage: "b.zip");
        Assert.Equal("b.zip", deep.Scope);
        Assert.False(deep.HasSavedScan);
        var french = Assert.Single(deep.Resources);
        Assert.Equal("fr", french.Language);
        Assert.Equal(ScanCoverageReason.NoSavedDecision, Assert.Single(french.Keys).Reason);
        Assert.Equal("a.zip", service.SelectedPackage);
        Assert.Equal("a.zip", new ProjectSettings(project).ScannedPackage);
    }

    [Fact]
    public void UnrealPackageShowsFreshLocaleAndNamespaceWithoutTreatingAllEntriesAsText()
    {
        using var ws = new TempWorkspace();
        string root = Directory.CreateDirectory(ws.PathOf("source")).FullName;
        const string english = "Demo/Content/Localization/Game/en/Game.locres";
        const string french = "Demo/Content/Localization/Game/fr/Game.locres";
        const string unknown = "Demo/Content/Assets/Texture.bin";
        const string package = "demo.pak";
        UnrealPakCodec.WritePatchPak(Path.Combine(root, package), "../../../", [
            new(english, Locres("Open the door.")),
            new(french, Locres("Ouvrir la porte.")),
            new(unknown, [1, 2, 3])
        ], targetVersion: 11);
        using var project = ProjectStore.Create(ws.PathOf("project"), "Synthetic PAK", root, "unreal");
        var service = new ProjectService(project);
        service.Scan();

        using var readOnly = ProjectStore.OpenReadOnly(project.DirectoryPath);
        var coverage = new ProjectService(readOnly);
        var quick = coverage.InspectScanCoverage(ScanCoverageMode.Quick);
        Assert.Contains(quick.Resources, row => row.Parent == package && row.Path == english);
        var deep = coverage.InspectScanCoverage(ScanCoverageMode.Deep, scopePackage: package);
        var en = deep.Resources.Single(row => row.Path == english);
        var fr = deep.Resources.Single(row => row.Path == french);
        Assert.Equal(package, en.Parent);
        Assert.Equal("en", en.Language);
        Assert.Equal("fr", fr.Language);
        Assert.Equal("Interface", Assert.Single(en.Keys).Table);
        Assert.Equal("Interface", Assert.Single(fr.Keys).Table);
        Assert.Equal(ScanCoverageReason.SavedSelection, Assert.Single(en.Keys).Reason);
        Assert.Equal(ScanCoverageReason.OtherLocale, Assert.Single(fr.Keys).Reason);
        Assert.Equal(ScanCoverageReason.UnknownFormat, deep.Resources.Single(row => row.Path == unknown).Reason);

        static byte[] Locres(string value) => UnrealLocresFormat.Write(new(3, [
            new(1, "Interface", [new(2, "Open", 3, value)])
        ]));
    }

    [Fact]
    public void DeeperInspectionReturnsSkippedBudgetAndHonorsCancellation()
    {
        using var ws = new TempWorkspace();
        string root = Directory.CreateDirectory(ws.PathOf("source")).FullName;
        using (var oversized = File.Create(Path.Combine(root, "oversized.json")))
            oversized.SetLength(25 * 1024 * 1024);
        using var project = ProjectStore.Create(ws.PathOf("project"), "Synthetic size limit", root, "generic");
        var service = new ProjectService(project);
        var result = service.InspectScanCoverage(ScanCoverageMode.Deep);
        var item = Assert.Single(result.Resources);
        Assert.Equal(ScanCoverageReason.Budget, item.Reason);
        Assert.False(item.Inspected);
        Assert.Empty(item.Keys);
        Assert.Throws<OperationCanceledException>(() => service.InspectScanCoverage(ScanCoverageMode.Deep, new CancellationToken(canceled: true)));
    }
}

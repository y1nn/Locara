using System.Text.Json;
using System.Text.Json.Nodes;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class OutputVerificationTests
{
    private static ProjectStore Fixture(TempWorkspace ws)
    {
        var source = Directory.CreateDirectory(ws.PathOf("source")).FullName;
        File.WriteAllText(Path.Combine(source, "ui.json"), """{"back":"Go back","next":"Next page"}""");
        var project = ProjectStore.Create(ws.PathOf("project"), "Synthetic", source, "generic");
        new ProjectService(project).Scan();
        foreach (var unit in project.Units())
        {
            unit.Target = unit.Source == "Go back" ? "عودة A12" : "الصفحة التالية";
            project.Save(unit, approve: unit.Source == "Go back");
        }
        return project;
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public void ReadOnlyAfterRestartChecksExactBuildScope(bool final, int count)
    {
        using var ws = new TempWorkspace();
        using (var project = Fixture(ws))
        {
            File.WriteAllBytes(ws.PathOf("source", "font.ttf"), ArabicFontCatalog.ResolveBilingual(null).Bytes);
            project.LastOutput = new ProjectService(project).Build(ws.PathOf("out"), final).Directory;
        }
        using var read = ProjectStore.OpenReadOnly(ws.PathOf("project"));
        var result = new ProjectService(read).VerifyOutput(read.LastOutput);
        Assert.Equal(OutputCheck.Passed, result.Build);
        Assert.Equal(OutputCheck.Passed, result.Paths);
        Assert.Equal(OutputCheck.Passed, result.ReadBack);
        Assert.Equal(OutputCheck.Passed, result.ApprovedIds);
        Assert.Equal(count, result.Expected);
        Assert.Equal(count, result.Matched);
        Assert.Equal(1, result.Approved);
        Assert.Equal(OutputCheck.Passed, result.Encoding);
        Assert.Equal(OutputCheck.Passed, result.Fonts);
        Assert.Equal(OutputCheck.Review, result.MixedDirection);
        Assert.Equal(1, result.Mixed);
        Assert.Equal(OutputCheck.Passed, result.Conflicts);
        Assert.Equal(OutputCheck.Untested, result.Installation);
        Assert.Equal(OutputCheck.Untested, result.Restoration);
        Assert.Equal(OutputCheck.Untested, result.Runtime);
        Assert.False(Directory.Exists(PackageInstaller.InPlaceReceiptDirectory(read)));
        Assert.DoesNotContain("عودة", File.ReadAllText(ws.PathOf("out", "manifest.json")));
        Assert.Contains("Go back", File.ReadAllText(ws.PathOf("source", "ui.json")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReopensArchiveAndChecksEmbeddedUnits(bool godot)
    {
        using var ws = new TempWorkspace();
        string source = ws.PathOf(godot ? "strings.pck" : "strings.zip");
        IContainerAdapter codec = godot ? new PckContainer() : new ZipContainer();
        var files = new List<Resource> { new("localization/en/ui.json", """{"start":"Play Game"}"""u8.ToArray()) };
        if (godot) files.Add(new("project.binary", "ECFG"u8.ToArray()));
        codec.Write(source, files, null, default);
        var original = File.ReadAllBytes(source);
        using var project = ProjectStore.Create(ws.PathOf("project"), "Demo", source);
        var service = new ProjectService(project);
        service.Scan();
        var unit = Assert.Single(project.Units());
        unit.Target = "ابدأ اللعب";
        project.Save(unit, approve: true);
        string folder = service.Build(ws.PathOf("out"), final: true).Directory;
        var result = service.VerifyOutput(folder);
        Assert.Equal(OutputCheck.Passed, result.ReadBack);
        Assert.Equal(OutputCheck.Passed, result.ApprovedIds);
        Assert.Equal(OutputCheck.Passed, result.Conflicts);
        Assert.Equal(1, result.Matched);
        Assert.Equal(OutputCheck.Passed, result.MixedDirection);
        Assert.Equal(original, File.ReadAllBytes(source));
    }
    [Fact]
    public void FailedUpdateRollsBackAndPendingRecoveryStaysUntouched()
    {
        using var ws = new TempWorkspace();
        using var project = Fixture(ws);
        var service = new ProjectService(project);
        var deployment = PackageInstaller.DeployInPlace(project, ws.PathOf("out"));
        string source = ws.PathOf("source", "ui.json");
        var installed = File.ReadAllBytes(source);
        string folder = deployment.Build.Directory;
        Assert.Throws<IOException>(() => PackageInstaller.DeployInPlace(project, folder));
        Assert.Equal(installed, File.ReadAllBytes(source));
        Assert.Equal(OutputCheck.Passed, service.VerifyOutput(folder).Rollback);
        string pending = Path.Combine(project.DirectoryPath, "live-install.pending.json");
        File.WriteAllText(pending, "{");
        var result = service.VerifyOutput(folder);
        Assert.Equal(OutputCheck.Failed, result.Conflicts);
        Assert.Equal(OutputCheck.Review, result.Rollback);
        Assert.Equal(OutputCheck.Untested, result.Installation);
        Assert.Equal("{", File.ReadAllText(pending));
        Assert.Equal(installed, File.ReadAllBytes(source));
    }
    [Fact]
    public void DistinguishesDamagedOutputStaleRowsAndLegacyManifest()
    {
        using var ws = new TempWorkspace();
        using var project = Fixture(ws);
        var service = new ProjectService(project);
        string folder = service.Build(ws.PathOf("out")).Directory;
        string file = ws.PathOf("out", "resources", "ui.json");
        var bytes = File.ReadAllBytes(file);
        File.WriteAllBytes(file, [0xff]);
        var damaged = service.VerifyOutput(folder);
        Assert.Equal(OutputCheck.Passed, damaged.Build);
        Assert.Equal(OutputCheck.Failed, damaged.ReadBack);
        Assert.Equal(new byte[] { 0xff }, File.ReadAllBytes(file));
        File.WriteAllBytes(file, bytes);
        var unit = project.Units().First();
        unit.Target = "تعديل";
        project.Save(unit, approve: true);
        var stale = service.VerifyOutput(folder);
        Assert.True(stale.Stale);
        Assert.Equal(OutputCheck.Passed, stale.ReadBack);
        Assert.Equal(OutputCheck.Review, stale.ApprovedIds);
        File.WriteAllText(ws.PathOf("out", "manifest.json"), "{}");
        Assert.Equal(OutputCheck.Untested, service.VerifyOutput(folder).Build);
        Assert.Throws<OperationCanceledException>(() => service.VerifyOutput(folder, cancellation: new CancellationToken(true)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DetectsWrongLocatorAndInvalidEncodingEvenWhenHashesAgree(bool badEncoding)
    {
        using var ws = new TempWorkspace();
        using var project = Fixture(ws);
        var service = new ProjectService(project);
        string folder = service.Build(ws.PathOf("out")).Directory;
        string file = ws.PathOf("out", "resources", "ui.json");
        if (badEncoding) File.WriteAllBytes(file, [0xff]);
        else File.WriteAllText(file, """{"next":"عودة A12","back":"الصفحة التالية"}""");
        string hash = Identity.Hash(File.ReadAllBytes(file));
        string path = ws.PathOf("out", "manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllText(path))!;
        manifest["files"]![0]!["hash"] = hash;
        string install = ws.PathOf("out", "install.json");
        var change = JsonSerializer.Deserialize<InstallManifest>(File.ReadAllText(install))!;
        File.WriteAllText(install, JsonSerializer.Serialize(change with { Changes = [change.Changes.Single() with { LocalizedHash = hash }] }));
        manifest["verification"]!["Install"] = Identity.Hash(File.ReadAllBytes(install));
        File.WriteAllText(path, manifest.ToJsonString());
        var result = service.VerifyOutput(folder);
        Assert.Equal(OutputCheck.Passed, result.ReadBack);
        Assert.Equal(OutputCheck.Failed, result.ApprovedIds);
        if (badEncoding) Assert.Equal(OutputCheck.Failed, result.Encoding);
        else Assert.NotNull(result.FirstMismatchId);
    }

    [Fact]
    public void RejectsEscapingManifestAndConflictingOriginal()
    {
        using var ws = new TempWorkspace();
        using var project = Fixture(ws);
        var service = new ProjectService(project);
        string folder = service.Build(ws.PathOf("out")).Directory;
        string source = ws.PathOf("source", "ui.json");
        File.WriteAllText(source, "{}");
        Assert.Equal(OutputCheck.Failed, service.VerifyOutput(folder).Conflicts);
        string path = ws.PathOf("out", "manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllText(path))!;
        manifest["files"]![0]!["path"] = "../source/ui.json";
        File.WriteAllText(path, manifest.ToJsonString());
        Assert.Equal(OutputCheck.Failed, service.VerifyOutput(folder).Paths);
        Assert.Equal("{}", File.ReadAllText(source));
    }

    [Fact]
    public void ChecksReceiptAndBackupsWithoutRestoringOrLaunching()
    {
        using var ws = new TempWorkspace();
        using var project = Fixture(ws);
        var service = new ProjectService(project);
        string source = ws.PathOf("source", "ui.json");
        var original = File.ReadAllBytes(source);
        string folder = service.Build(ws.PathOf("out"), final: true).Directory;
        var installed = PackageInstaller.InstallInPlace(project, folder);
        string backup = Path.Combine(installed.ReceiptDirectory, "original", "ui.json");
        var result = service.VerifyOutput(folder);
        Assert.Equal(OutputCheck.Passed, result.Installation);
        Assert.Equal(OutputCheck.Passed, result.Rollback);
        Assert.Equal(OutputCheck.Untested, result.Runtime);
        Assert.Equal(original, File.ReadAllBytes(backup));
        File.WriteAllText(backup, "broken");
        Assert.Equal(OutputCheck.Failed, service.VerifyOutput(folder).Rollback);
        Assert.Equal("broken", File.ReadAllText(backup));
        File.WriteAllBytes(backup, original);
        var localized = File.ReadAllBytes(source);
        File.WriteAllBytes(source, original);
        Assert.Equal(OutputCheck.Passed, service.VerifyOutput(folder).Restoration);
        File.WriteAllBytes(source, localized);
        Assert.Equal(1, PackageInstaller.RestoreInPlace(project));
        Assert.Equal(original, File.ReadAllBytes(source));
        Assert.Equal(OutputCheck.Untested, service.VerifyOutput(folder).Installation);
    }
}

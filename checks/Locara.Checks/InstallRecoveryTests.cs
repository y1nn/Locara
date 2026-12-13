using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class InstallRecoveryTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    public void DamagedReceiptPreservesEveryBackup(string? receipt)
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        string live = PackageInstaller.InPlaceReceiptDirectory(project);
        string nested = Directory.CreateDirectory(Path.Combine(live, "original", "locale")).FullName;
        File.WriteAllBytes(Path.Combine(nested, "ui.json"), [0, 0xff, 1, 2]);
        File.WriteAllBytes(Path.Combine(live, "original", "other.bin"), [7, 0, 9]);
        if (receipt != null) File.WriteAllText(Path.Combine(live, "receipt.json"), receipt);
        var before = Snapshot(live);

        var inspection = PackageInstaller.InspectInPlaceStatus(project);
        Assert.Equal(InPlaceInstallHealth.RecoveryRequired, inspection.Health);
        Assert.Equal(live, inspection.ReceiptDirectory);
        Assert.Contains(live, inspection.Diagnostic);
        Assert.Null(PackageInstaller.GetInPlaceStatus(project));
        var error = Assert.Throws<InvalidOperationException>(() => PackageInstaller.InstallInPlace(project, ws.PathOf("unused")));
        Assert.Equal(inspection.Diagnostic, error.Message);
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.DeployInPlace(project, ws.PathOf("unused")));
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.ClearInPlaceRecord(project));
        AssertSnapshot(before, live);
    }

    [Fact]
    public void InvalidReplacementPreservesVerifiedRestoredReceipt()
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        string target = ws.PathOf("game", "ui.json");
        byte[] original = File.ReadAllBytes(target);
        var first = PackageInstaller.DeployInPlace(project, ws.PathOf("v1"));
        string live = first.Install.ReceiptDirectory;
        var before = Snapshot(live);
        File.WriteAllBytes(target, original);
        Assert.Equal(InPlaceInstallHealth.VerifiedRestored, PackageInstaller.InspectInPlaceStatus(project).Health);
        File.WriteAllBytes(Path.Combine(first.Build.Directory, "resources", "ui.json"), [0xff]);
        Assert.ThrowsAny<IOException>(() => PackageInstaller.InstallInPlace(project, first.Build.Directory));
        AssertSnapshot(before, live);
        Assert.Equal(original, File.ReadAllBytes(target));
        AssertNoStaging(project);
    }

    [Fact]
    public void FailedUpdateRestoresPreviousLocalizationAndStandalonePlugin()
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws, unity: true);
        string target = ws.PathOf("game", "ui.json");
        byte[] original = File.ReadAllBytes(target);
        var first = PackageInstaller.DeployInPlace(project, ws.PathOf("v1"));
        string live = first.Install.ReceiptDirectory;
        var previous = Snapshot(live);
        var plugin = UnityClassicRtlPlugin.InstallStandalone(project);
        var standaloneReceipt = Snapshot(plugin.ReceiptDirectory);
        var installedGame = Snapshot(ws.PathOf("game"));
        new ProjectSettings(project).IncludeClassicUnityRtlPlugin = true;

        // Preview reads the restored originals. Build then rejects the occupied output directory.
        var error = Assert.Throws<IOException>(() => PackageInstaller.DeployInPlace(project, first.Build.Directory));
        Assert.Contains("new output directory", error.Message);
        AssertSnapshot(installedGame, ws.PathOf("game"));
        AssertSnapshot(previous, live);
        AssertSnapshot(standaloneReceipt, plugin.ReceiptDirectory);
        Assert.Equal(UnityRtlPluginStatus.InstalledStandalone, UnityClassicRtlPlugin.Inspect(project).Status);
        AssertNoStaging(project);
        PackageInstaller.RestoreInPlace(project);
        Assert.Equal(original, File.ReadAllBytes(target));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAfterBuildRestoresPreviousDeploymentOrPreservesRecoveryFiles(bool externalWrite)
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        string target = ws.PathOf("game", "ui.json");
        byte[] original = File.ReadAllBytes(target);
        string live = PackageInstaller.DeployInPlace(project, ws.PathOf("v1")).Install.ReceiptDirectory;
        byte[] installed = File.ReadAllBytes(target);
        var previous = Snapshot(live);
        string output = ws.PathOf("v2");
        using var cancel = new CancellationTokenSource();
        // Hold the LastOutput write after Build publishes v2, so cancellation occurs with originals on disk.
        using var writer = new ProjectStore(project.DirectoryPath);
        writer.Execute("BEGIN IMMEDIATE");
        var deploy = Task.Run(() => PackageInstaller.DeployInPlace(project, output, cancellation: cancel.Token));
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!Directory.Exists(output) && !deploy.IsCompleted) await Task.Delay(20, timeout.Token);
            Assert.Equal(original, File.ReadAllBytes(target));
            if (externalWrite) File.WriteAllBytes(target, [1, 2, 3]);
        }
        finally
        {
            cancel.Cancel();
            writer.Execute("ROLLBACK");
            if (externalWrite)
            {
                var error = await Assert.ThrowsAsync<IOException>(() => deploy);
                string snapshot = Assert.Single(Directory.GetDirectories(
                    Path.Combine(project.DirectoryPath, "backups"), "live-install-prev-*"));
                Assert.Contains(snapshot, error.Message);
                Assert.Equal(installed, File.ReadAllBytes(Path.Combine(snapshot, "localized", "ui.json")));
            }
            else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => deploy);
        }
        AssertSnapshot(previous, live);
        if (externalWrite)
        {
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(target));
            return;
        }
        Assert.Equal(installed, File.ReadAllBytes(target));
        AssertNoStaging(project);
        PackageInstaller.RestoreInPlace(project);
        Assert.Equal(original, File.ReadAllBytes(target));
    }

    [Fact]
    public void SuccessfulUpdatePublishesNewReceiptAndRestoresOriginalBytes()
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        string target = ws.PathOf("game", "ui.json");
        byte[] original = File.ReadAllBytes(target);
        var first = PackageInstaller.DeployInPlace(project, ws.PathOf("v1"));
        Assert.Contains("عودة", File.ReadAllText(target));
        var unit = project.Units().Single();
        unit.Target = "رجوع";
        project.Save(unit, approve: true);
        var updated = PackageInstaller.DeployInPlace(project, ws.PathOf("v2"));
        Assert.True(updated.UpdatedExisting);
        Assert.Equal(first.Install.ReceiptDirectory, updated.Install.ReceiptDirectory);
        Assert.Contains("رجوع", File.ReadAllText(target));
        Assert.Equal(InPlaceInstallHealth.Installed, PackageInstaller.InspectInPlaceStatus(project).Health);
        AssertNoStaging(project);
        Assert.Equal(1, PackageInstaller.RestoreInPlace(project));
        Assert.Equal(original, File.ReadAllBytes(target));
        Assert.Equal(InPlaceInstallHealth.Absent, PackageInstaller.InspectInPlaceStatus(project).Health);
    }

    [Fact]
    public void SwitchingSourceCannotUpdateOrDropTheOriginalInstallation()
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        var first = PackageInstaller.DeployInPlace(project, ws.PathOf("v1"));
        var installed = Snapshot(ws.PathOf("game"));
        var backup = Snapshot(first.Install.ReceiptDirectory);
        string other = Directory.CreateDirectory(ws.PathOf("other")).FullName;
        File.WriteAllText(Path.Combine(other, "ui.json"), """{"back":"Back"}""");
        project.ChangeSource(other);
        new ProjectService(project).Scan();
        var unit = project.Units().Single();
        unit.Target = "رجوع";
        project.Save(unit, true);
        var error = Assert.Throws<InvalidOperationException>(() => PackageInstaller.DeployInPlace(project, ws.PathOf("v2")));
        using var reopened = new ProjectStore(project.DirectoryPath);
        var overview = InstallationOverview.Read(reopened);
        Assert.Equal(other, overview.Destination);
        Assert.Equal(InPlaceInstallHealth.DifferentDestination, overview.Inspection.Health);
        Assert.Equal(ws.PathOf("game"), overview.Inspection.RestoreDestination);
        Assert.Contains(other, error.Message);
        Assert.Contains(ws.PathOf("game"), error.Message);
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.ClearInPlaceRecord(project));
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.RestoreInPlace(project));
        AssertSnapshot(installed, ws.PathOf("game"));
        AssertSnapshot(backup, first.Install.ReceiptDirectory);
        Assert.DoesNotContain("رجوع", File.ReadAllText(Path.Combine(other, "ui.json")));
    }

    [Fact]
    public void InterruptedFirstInstallIsNotMistakenForAnEmptyProject()
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        var install = PackageInstaller.DeployInPlace(project, ws.PathOf("v1"));
        string next = Path.Combine(project.DirectoryPath, "live-install-next-" + Guid.NewGuid().ToString("N"));
        Directory.Move(install.Install.ReceiptDirectory, next);
        var backup = Snapshot(next);
        Assert.Equal(InPlaceInstallHealth.RecoveryRequired, PackageInstaller.InspectInPlaceStatus(project).Health);
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.ClearInPlaceRecord(project));
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.DeployInPlace(project, ws.PathOf("v2")));
        AssertSnapshot(backup, next);
        Assert.Equal(1, PackageInstaller.RestoreInPlace(project));
        Assert.Equal("""{"back":"Back"}""", File.ReadAllText(ws.PathOf("game", "ui.json")));
        Assert.Equal(InPlaceInstallHealth.Absent, PackageInstaller.InspectInPlaceStatus(project).Health);
        string archive = Assert.Single(Directory.GetDirectories(Path.Combine(project.DirectoryPath, "backups"), "interrupted-*"));
        AssertSnapshot(backup, Path.Combine(archive, Path.GetFileName(next)));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(4, false)]
    public void ReopenedProjectRestoresInterruptedUpdate(int phase, bool promoted)
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        string destination = ws.PathOf("game");
        string target = ws.PathOf("game", "ui.json");
        var original = File.ReadAllBytes(target);
        string id = Guid.NewGuid().ToString("N");
        string journal = Path.Combine(project.DirectoryPath, "live-install.pending.json");
        string next = Path.Combine(project.DirectoryPath, "live-install-next-" + id);
        string live = PackageInstaller.DeployInPlace(project, ws.PathOf("v1")).Install.ReceiptDirectory;
        string previous = Directory.CreateDirectory(Path.Combine(project.DirectoryPath, "backups", "live-install-prev-" + id)).FullName;
        if (phase is 1 or 2)
        {
            string old = Path.Combine(previous, "old-receipt");
            Directory.Move(live, old);
            File.WriteAllBytes(target, original);
            var unit = project.Units().Single();
            unit.Target = "رجوع";
            project.Save(unit, true);
            PackageInstaller.DeployInPlace(project, ws.PathOf("v2"));
            if (!promoted) Directory.Move(live, next);
            if (phase == 1) Directory.Move(old, live);
        }
        File.WriteAllText(journal, JsonSerializer.Serialize(new { Id = id, Destination = destination, FoldPlugin = false, Phase = phase, HadLive = true }));
        using var reopened = new ProjectStore(project.DirectoryPath);
        var status = PackageInstaller.InspectInPlaceStatus(reopened);
        Assert.Equal(InPlaceInstallHealth.RecoveryRequired, status.Health);
        Assert.Equal(destination, status.RestoreDestination);
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.ClearInPlaceRecord(reopened));
        var installed = File.ReadAllBytes(target);
        File.WriteAllText(target, "unexpected external update");
        Assert.Throws<IOException>(() => PackageInstaller.RestoreInPlace(reopened));
        Assert.Equal("unexpected external update", File.ReadAllText(target));
        Assert.True(File.Exists(journal));
        File.WriteAllBytes(target, installed);
        Assert.Equal(1, PackageInstaller.RestoreInPlace(reopened));
        Assert.False(File.Exists(journal));
        Assert.Equal(original, File.ReadAllBytes(target));
        Assert.Equal(InPlaceInstallHealth.Absent, PackageInstaller.InspectInPlaceStatus(reopened).Health);
    }

    [Fact]
    public void CorruptJournalBlocksStandalonePluginAndPackageChanges()
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws, unity: true);
        var plugin = UnityClassicRtlPlugin.InstallStandalone(project);
        var game = Snapshot(ws.PathOf("game"));
        var backup = Snapshot(plugin.ReceiptDirectory);
        File.WriteAllText(Path.Combine(project.DirectoryPath, "live-install.pending.json"), "{");
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.RestoreInPlace(project));
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.ClearInPlaceRecord(project));
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.DeployInPlace(project, ws.PathOf("v1")));
        Assert.Throws<InvalidOperationException>(() => UnityClassicRtlPlugin.InstallStandalone(project));
        Assert.Throws<InvalidOperationException>(() => UnityClassicRtlPlugin.UninstallStandalone(project));
        AssertSnapshot(game, ws.PathOf("game"));
        AssertSnapshot(backup, plugin.ReceiptDirectory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CopyRestoreChecksProjectAndDestinationBeforeWriting(bool legacy)
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        string copy = Directory.CreateDirectory(ws.PathOf("copy")).FullName;
        string target = Path.Combine(copy, "ui.json");
        File.Copy(ws.PathOf("game", "ui.json"), target);
        var build = new ProjectService(project).Build(ws.PathOf("out"));
        string receipt = PackageInstaller.Install(project, build.Directory, copy).ReceiptDirectory;
        if (legacy)
        {
            string path = Path.Combine(receipt, "receipt.json");
            var data = JsonSerializer.Deserialize<InstallReceipt>(File.ReadAllText(path))!;
            File.WriteAllText(path, JsonSerializer.Serialize(data with { CopyBinding = null }));
            Assert.Throws<InvalidOperationException>(() => PackageInstaller.RestoreCopy(project, receipt));
        }
        using var other = ProjectStore.Create(ws.PathOf("other"), "Other", ws.PathOf("game"), "generic");
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.RestoreCopy(other, receipt, copy));
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.RestoreCopy(project, receipt, ws.PathOf("other")));
        Assert.Contains("عودة", File.ReadAllText(target));
        Assert.Equal(1, PackageInstaller.RestoreCopy(project, receipt, legacy ? copy : null));
        Assert.Equal("""{"back":"Back"}""", File.ReadAllText(target));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SteamTrialRecoveryChecksJournalAndReleasesUnlaunchedTrial(bool recoverOnReopen)
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        string destination = ws.PathOf("game");
        string target = ws.PathOf("game", "ui.json");
        var original = File.ReadAllBytes(target);
        var build = new ProjectService(project).Build(ws.PathOf("out"));
        var trial = new SteamTrialJournal(ws.PathOf("journals"), _ => null,
            (path, _) => Assert.Equal(destination, path), PackageInstaller.RestoreGenericTrial);
        string journal = trial.JournalFor(destination);
        string receipt = Path.Combine(journal, "receipt.json");
        using (SteamTrialJournal.LockJournal(journal))
        {
            PackageInstaller.InstallGenericTrial(build.Directory, destination, journal, () => { }, default);
            string valid = File.ReadAllText(receipt);
            var modified = JsonSerializer.Deserialize<InstallReceipt>(valid)! with { Destination = ws.PathOf("other") };
            File.WriteAllText(receipt, JsonSerializer.Serialize(modified));
            await Assert.ThrowsAsync<InvalidDataException>(() => trial.Finish(journal, "Test", null));
            File.WriteAllText(receipt, valid);
            await trial.RecoverPending(null, default);
            Assert.True(File.Exists(receipt));
            Assert.Contains("عودة", File.ReadAllText(target));
            if (!recoverOnReopen) Assert.False(await trial.Finish(journal, "Test", null));
        }
        if (recoverOnReopen) await trial.RecoverPending(null, default);
        Assert.False(File.Exists(receipt));
        Assert.Equal(original, File.ReadAllBytes(target));
    }

    [Fact]
    public void StandalonePluginReceiptCannotRedirectToAnotherGame()
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws, unity: true);
        var plugin = UnityClassicRtlPlugin.InstallStandalone(project);
        var game = Snapshot(ws.PathOf("game"));
        var backup = Snapshot(plugin.ReceiptDirectory);
        string other = Directory.CreateDirectory(ws.PathOf("other")).FullName;
        project.ChangeSource(other);
        Assert.Throws<InvalidDataException>(() => UnityClassicRtlPlugin.InstallStandalone(project));
        Assert.Throws<InvalidDataException>(() => UnityClassicRtlPlugin.UninstallStandalone(project));
        AssertSnapshot(game, ws.PathOf("game"));
        AssertSnapshot(backup, plugin.ReceiptDirectory);
        Assert.Empty(Directory.GetFileSystemEntries(other));
    }

    private static ProjectStore CreateProject(TempWorkspace ws, bool unity = false)
    {
        string game = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        if (unity) Directory.CreateDirectory(Path.Combine(game, "Game_Data", "Managed"));
        File.WriteAllText(Path.Combine(game, "ui.json"), """{"back":"Back"}""");
        var project = ProjectStore.Create(ws.PathOf("project"), "Game", game, unity ? "unity" : "generic");
        new ProjectSettings(project).IncludeClassicUnityRtlPlugin = false;
        new ProjectService(project).Scan();
        var unit = project.Units().Single();
        unit.Target = "عودة";
        project.Save(unit, approve: true);
        return project;
    }

    private static Dictionary<string, byte[]> Snapshot(string directory) =>
        Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .ToDictionary(file => Path.GetRelativePath(directory, file), File.ReadAllBytes);

    private static void AssertSnapshot(Dictionary<string, byte[]> expected, string directory)
    {
        var actual = Snapshot(directory);
        Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
        foreach (var (path, bytes) in expected) Assert.Equal(bytes, actual[path]);
    }

    private static void AssertNoStaging(ProjectStore project)
    {
        Assert.Empty(Directory.GetDirectories(project.DirectoryPath, "live-install-*", SearchOption.AllDirectories));
    }
}

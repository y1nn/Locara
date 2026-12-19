using System.Diagnostics.Tracing;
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

    private static string InstallSyntheticCopy(TempWorkspace ws, ProjectStore project, bool legacy = false)
    {
        string copy = Directory.CreateDirectory(ws.PathOf("copy")).FullName;
        string package = Directory.CreateDirectory(ws.PathOf("package")).FullName;
        var changes = new List<PackageChange>();
        foreach (string name in new[] { "first.txt", "second.txt" })
        {
            string original = ws.PathOf("game", name);
            File.WriteAllText(original, "original " + name);
            File.Copy(original, Path.Combine(copy, name));
            string translated = Path.Combine(package, name);
            File.WriteAllText(translated, "ترجمة " + name);
            changes.Add(new(name, PackageInstaller.FileHash(original), PackageInstaller.FileHash(translated)));
        }
        File.WriteAllText(Path.Combine(package, "install.json"), JsonSerializer.Serialize(new InstallManifest(".", changes)));
        File.WriteAllText(Path.Combine(package, "manifest.json"), JsonSerializer.Serialize(new { project = project.Info.Name }));
        string receipt = PackageInstaller.Install(project, package, copy).ReceiptDirectory;
        if (legacy)
            File.WriteAllText(Path.Combine(receipt, "receipt.json"), JsonSerializer.Serialize(new InstallReceipt(copy, changes)));
        return receipt;
    }

    private static T RejectCopyRestore<T>(TempWorkspace ws, string receipt, Action action) where T : Exception
    {
        var before = Snapshot(ws.PathOf("copy"));
        var source = Snapshot(ws.PathOf("game"));
        var recovery = Snapshot(receipt);
        T error = Assert.ThrowsAny<T>(action);
        AssertSnapshot(before, ws.PathOf("copy"));
        AssertSnapshot(source, ws.PathOf("game"));
        AssertSnapshot(recovery, receipt);
        Assert.Empty(Directory.GetDirectories(receipt, "restore-*"));
        return error;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CopyRestoreSafetyValidatesProjectSourceAndSelectedCopy(bool legacy)
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        string receipt = InstallSyntheticCopy(ws, project, legacy);
        string copy = ws.PathOf("copy");
        if (legacy)
            Assert.Contains("--destination", RejectCopyRestore<InvalidOperationException>(ws, receipt,
                () => PackageInstaller.RestoreCopy(project, receipt)).Message);
        using var other = ProjectStore.Create(ws.PathOf("other"), legacy ? "Other" : project.Info.Name, ws.PathOf("game"));
        RejectCopyRestore<InvalidOperationException>(ws, receipt, () => PackageInstaller.RestoreCopy(other, receipt, copy));
        RejectCopyRestore<InvalidOperationException>(ws, receipt, () => PackageInstaller.RestoreCopy(project, receipt, ws.PathOf("game")));

        string unrelated = Directory.CreateDirectory(ws.PathOf("different-source")).FullName;
        File.WriteAllText(Path.Combine(unrelated, "first.txt"), "not the same game");
        project.ChangeSource(unrelated);
        if (legacy)
            RejectCopyRestore<IOException>(ws, receipt, () => PackageInstaller.RestoreCopy(project, receipt, copy));
        else
            RejectCopyRestore<InvalidOperationException>(ws, receipt, () => PackageInstaller.RestoreCopy(project, receipt, copy));
        project.ChangeSource(ws.PathOf("game"));
        var recovery = Snapshot(receipt);
        Assert.Equal(2, PackageInstaller.RestoreCopy(project, receipt, legacy ? copy : null));
        Assert.Equal(0, PackageInstaller.RestoreCopy(project, receipt, copy));
        foreach (string name in new[] { "first.txt", "second.txt" })
            Assert.Equal(File.ReadAllBytes(ws.PathOf("game", name)), File.ReadAllBytes(Path.Combine(copy, name)));
        AssertSnapshot(recovery, receipt);
    }

    [Theory]
    [InlineData("invalid-json")]
    [InlineData("empty")]
    [InlineData("duplicate")]
    [InlineData("unsafe-path")]
    [InlineData("binding")]
    [InlineData("redirect")]
    [InlineData("changes")]
    [InlineData("legacy-manifest")]
    [InlineData("legacy-install")]
    [InlineData("legacy-source")]
    [InlineData("trial-lock")]
    [InlineData("stale-source")]
    [InlineData("missing-backup")]
    [InlineData("corrupt-backup")]
    public void CopyRestoreSafetyRejectsInconsistentDataBeforeWriting(string fault)
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        string receipt = InstallSyntheticCopy(ws, project, fault.StartsWith("legacy-", StringComparison.Ordinal));
        string path = Path.Combine(receipt, "receipt.json");
        var data = JsonSerializer.Deserialize<InstallReceipt>(File.ReadAllText(path))!;
        string backup = Path.Combine(receipt, "original", "second.txt");
        string destination = ws.PathOf("copy");
        void Rewrite(InstallReceipt changed) => File.WriteAllText(path, JsonSerializer.Serialize(changed));
        switch (fault)
        {
            case "invalid-json": File.WriteAllText(path, "{"); break;
            case "empty": Rewrite(data with { Changes = [] }); break;
            case "duplicate": Rewrite(data with { Changes = [data.Changes[0], data.Changes[0]] }); break;
            case "unsafe-path": Rewrite(data with { Changes = [data.Changes[0] with { Path = "../outside" }] }); break;
            case "binding": Rewrite(data with { CopyBinding = "" }); break;
            case "redirect":
                destination = Directory.CreateDirectory(ws.PathOf("other-copy")).FullName;
                foreach (var file in data.Changes) File.Copy(ws.PathOf("copy", file.Path), Path.Combine(destination, file.Path));
                Rewrite(data with { Destination = destination });
                break;
            case "changes": Rewrite(data with { Changes = [data.Changes[0]] }); break;
            case "legacy-manifest": File.WriteAllText(ws.PathOf("package", "manifest.json"), "{}"); break;
            case "legacy-install": File.WriteAllText(ws.PathOf("package", "install.json"), """{"Changes":[]}"""); break;
            case "legacy-source":
                destination = ws.PathOf("game");
                Rewrite(data with { Destination = destination });
                break;
            case "trial-lock": File.WriteAllText(Path.Combine(receipt, "trial.lock"), "trial"); break;
            case "stale-source":
                project.Set("source", Directory.CreateDirectory(ws.PathOf("unregistered")).FullName);
                break;
            case "missing-backup": File.Move(backup, backup + ".unavailable"); break;
            case "corrupt-backup": File.WriteAllText(backup, "corrupt"); break;
            default: throw new ArgumentOutOfRangeException(nameof(fault));
        }

        var before = Snapshot(destination);
        void Restore() => PackageInstaller.RestoreCopy(project, receipt, destination);
        if (fault is "redirect" or "binding" or "legacy-manifest" or "legacy-source" or "trial-lock" or "stale-source")
            RejectCopyRestore<InvalidOperationException>(ws, receipt, Restore);
        else if (fault is "missing-backup" or "corrupt-backup")
            RejectCopyRestore<IOException>(ws, receipt, Restore);
        else
            RejectCopyRestore<InvalidDataException>(ws, receipt, Restore);
        AssertSnapshot(before, destination);
    }

    [Fact]
    public void CopyRestoreSafetyMissingLegacyDestinationCannotBeRecreated()
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        string receipt = InstallSyntheticCopy(ws, project, legacy: true);
        string path = Path.Combine(receipt, "receipt.json");
        var data = JsonSerializer.Deserialize<InstallReceipt>(File.ReadAllText(path))!;
        string missing = ws.PathOf("missing");
        File.WriteAllText(path, JsonSerializer.Serialize(data with { Destination = missing }));
        RejectCopyRestore<DirectoryNotFoundException>(ws, receipt, () => PackageInstaller.RestoreCopy(project, receipt, missing));
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public void CopyRestoreSafetyCancellationAfterFirstWriteRollsBackAndAllowsRetry()
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        string receipt = InstallSyntheticCopy(ws, project);
        using var stop = new CancellationTokenSource();
        bool observedWrite = false;
        using (var listener = new RestoreProgressListener(() =>
        {
            if (stop.IsCancellationRequested || !Directory.EnumerateFiles(ws.PathOf("copy"), "second.txt.locara-*").Any()) return;
            observedWrite = File.ReadAllText(ws.PathOf("copy", "first.txt")) == "original first.txt";
            stop.Cancel();
        }))
        {
            var error = RejectCopyRestore<OperationCanceledException>(ws, receipt,
                () => PackageInstaller.RestoreCopy(project, receipt, cancellation: stop.Token));
            Assert.Equal(stop.Token, error.CancellationToken);
        }
        Assert.True(observedWrite);
        Assert.Equal(2, PackageInstaller.RestoreCopy(project, receipt));
    }

    [Fact]
    public void CopyRestoreSafetyDetectsRunningProcessInCopy()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        string receipt = InstallSyntheticCopy(ws, project);
        // Keep a harmless process waiting on stdin in the synthetic copy until the check finishes.
        string executable = ws.PathOf("copy", "fixture.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), executable);
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(executable)
        {
            Arguments = "/d /q",
            WorkingDirectory = ws.PathOf("copy"),
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
        })!;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            var error = RejectCopyRestore<InvalidOperationException>(ws, receipt,
                () => PackageInstaller.RestoreCopy(project, receipt, ws.PathOf("copy")));
            Assert.Contains("fixture.exe", error.Message);
        }
        finally
        {
            process.StandardInput.Close();
            Assert.True(process.WaitForExit(10000));
        }
        Assert.Equal(2, PackageInstaller.RestoreCopy(project, receipt));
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

    [Fact]
    public void PartialExternalUpdateCannotDiscardOriginalsThroughReceiptCleanup()
    {
        using var ws = new TempWorkspace();
        using var project = CreatePartiallyUpdatedGame(ws);
        string live = PackageInstaller.InPlaceReceiptDirectory(project);
        var backups = Snapshot(live);
        var game = Snapshot(ws.PathOf("game"));
        var inspection = PackageInstaller.InspectInPlaceStatus(project);
        Assert.Equal(InPlaceInstallHealth.ModifiedExternally, inspection.Health);
        Assert.Equal(1, inspection.State!.ModifiedCount);
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.DeployInPlace(project, ws.PathOf("blocked")));

        Assert.Throws<InvalidOperationException>(() => PackageInstaller.ClearInPlaceRecord(project));
        AssertSnapshot(backups, live);
        AssertSnapshot(game, ws.PathOf("game"));
    }

    [Fact]
    public void ConfirmedPartialUpdateRestoresOnlyRemainingTranslationAndArchivesWholeReceipt()
    {
        using var ws = new TempWorkspace();
        using var project = CreatePartiallyUpdatedGame(ws);
        string live = PackageInstaller.InPlaceReceiptDirectory(project);
        var backups = Snapshot(live);
        byte[] external = File.ReadAllBytes(ws.PathOf("game", "menu.json"));
        byte[] original = backups[Path.Combine("original", "ui.json")];
        string archive = PackageInstaller.AcceptExternalUpdate(project, ws.PathOf("game"));

        AssertSnapshot(backups, archive);
        Assert.False(Directory.Exists(live));
        Assert.Equal(external, File.ReadAllBytes(ws.PathOf("game", "menu.json")));
        Assert.Equal(original, File.ReadAllBytes(ws.PathOf("game", "ui.json")));
        using var reopened = new ProjectStore(project.DirectoryPath);
        Assert.Equal(InPlaceInstallHealth.Absent, PackageInstaller.InspectInPlaceStatus(reopened).Health);
        var baseline = Snapshot(ws.PathOf("game"));
        new ProjectService(reopened).Scan();
        var start = reopened.Units().Single(u => u.Locator == "/start");
        Assert.Equal("Play now", start.Source);
        start.Target = "العب الآن";
        reopened.Save(start, approve: true);
        Assert.Equal(2, PackageInstaller.DeployInPlace(reopened, ws.PathOf("v2")).Install.Files);
        Assert.Equal(2, PackageInstaller.RestoreInPlace(reopened));
        AssertSnapshot(baseline, ws.PathOf("game"));
        AssertSnapshot(backups, archive);
    }

    [Fact]
    public void CancelledOrMisdirectedExternalUpdatePreservesGameAndRecoveryData()
    {
        using var ws = new TempWorkspace();
        using var project = CreatePartiallyUpdatedGame(ws);
        string live = PackageInstaller.InPlaceReceiptDirectory(project);
        var backups = Snapshot(live);
        var game = Snapshot(ws.PathOf("game"));
        Assert.Throws<OperationCanceledException>(() =>
            PackageInstaller.AcceptExternalUpdate(project, ws.PathOf("game"), new CancellationToken(canceled: true)));
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.AcceptExternalUpdate(project, ws.PathOf("other")));
        AssertSnapshot(backups, live);
        AssertSnapshot(game, ws.PathOf("game"));
        Assert.Equal(InPlaceInstallHealth.ModifiedExternally, PackageInstaller.InspectInPlaceStatus(project).Health);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void CancellingPartialUpdateAfterFirstRestoreRollsBackAndAllowsRetry(int installedFiles)
    {
        using var ws = new TempWorkspace();
        string game = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        using var project = ProjectStore.Create(ws.PathOf("project"), "Game", game, "generic");
        string package = Directory.CreateDirectory(ws.PathOf("package")).FullName;
        var changes = new List<PackageChange>();
        string[] names = ["external.txt", "first.txt", "second.txt", "third.txt"];
        foreach (string name in names.Take(installedFiles))
        {
            File.WriteAllText(Path.Combine(game, name), "Original " + name);
            File.WriteAllText(Path.Combine(package, name), "ترجمة " + name);
            changes.Add(new(name, PackageInstaller.FileHash(Path.Combine(game, name)),
                PackageInstaller.FileHash(Path.Combine(package, name))));
        }
        File.WriteAllText(Path.Combine(package, "install.json"), JsonSerializer.Serialize(new InstallManifest(".", changes)));
        var originals = Snapshot(game);
        var install = PackageInstaller.InstallInPlace(project, package);
        Assert.Equal(installedFiles, install.Files);
        string live = install.ReceiptDirectory;
        File.WriteAllText(Path.Combine(game, "external.txt"), "External update");
        var installed = Snapshot(game);
        var receipt = Snapshot(live);
        Assert.NotEqual(originals["first.txt"], installed["first.txt"]);
        Assert.NotEqual(originals["second.txt"], installed["second.txt"]);

        using var cancel = new CancellationTokenSource();
        byte[]? firstAtCancellation = null, secondAtCancellation = null;
        Exception? error;
        using (var listener = new RestoreProgressListener(() =>
        {
            // The second replacement has been staged for verification but not yet committed.
            if (cancel.IsCancellationRequested || !Directory.EnumerateFiles(game, "second.txt.locara-*").Any()) return;
            firstAtCancellation = File.ReadAllBytes(Path.Combine(game, "first.txt"));
            secondAtCancellation = File.ReadAllBytes(Path.Combine(game, "second.txt"));
            cancel.Cancel();
        }))
        {
            error = Record.Exception(() => PackageInstaller.AcceptExternalUpdate(project, game, cancel.Token));
        }
        Assert.True(cancel.IsCancellationRequested, "The second replacement was never observed.");
        Assert.Equal(originals["first.txt"], firstAtCancellation);
        Assert.Equal(installed["second.txt"], secondAtCancellation);
        Assert.Equal(cancel.Token, Assert.IsType<OperationCanceledException>(error).CancellationToken);
        AssertSnapshot(installed, game);
        AssertSnapshot(receipt, live);
        string backups = Path.Combine(project.DirectoryPath, "backups");
        if (Directory.Exists(backups)) Assert.Empty(Directory.GetFileSystemEntries(backups));
        Assert.Equal(InPlaceInstallHealth.ModifiedExternally, PackageInstaller.InspectInPlaceStatus(project).Health);

        string archive = PackageInstaller.AcceptExternalUpdate(project, game);
        Assert.Equal(Path.GetFullPath(archive), Assert.Single(Directory.GetFileSystemEntries(backups)));
        originals["external.txt"] = installed["external.txt"];
        AssertSnapshot(originals, game);
        AssertSnapshot(receipt, archive);
        Assert.False(Directory.Exists(live));
    }

    // Containers.Copy rents a buffer synchronously during each file hash. Observe the actual
    // on-disk transition on the installer thread, without polling or altering the installer.
    private sealed class RestoreProgressListener(Action observe) : EventListener
    {
        private readonly int threadId = Environment.CurrentManagedThreadId;
        private bool observing;

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "System.Buffers.ArrayPoolEventSource")
                EnableEvents(source, EventLevel.Verbose);
        }

        protected override void OnEventWritten(EventWrittenEventArgs data)
        {
            if (Environment.CurrentManagedThreadId != threadId || observing || data.EventName != "BufferRented") return;
            observing = true;
            try { observe(); }
            finally { observing = false; }
        }
    }

    [Fact]
    public void DamagedBackupBlocksPartialUpdateBeforeAnyFileIsChanged()
    {
        using var ws = new TempWorkspace();
        using var project = CreatePartiallyUpdatedGame(ws);
        string live = PackageInstaller.InPlaceReceiptDirectory(project);
        File.WriteAllText(Path.Combine(live, "original", "ui.json"), "corrupt");
        var backups = Snapshot(live);
        var game = Snapshot(ws.PathOf("game"));
        Assert.ThrowsAny<IOException>(() => PackageInstaller.AcceptExternalUpdate(project, ws.PathOf("game")));
        AssertSnapshot(backups, live);
        AssertSnapshot(game, ws.PathOf("game"));
    }

    [Fact]
    public void BlockedArchiveDirectoryLeavesPartialUpdateAndLiveReceiptUntouched()
    {
        using var ws = new TempWorkspace();
        using var project = CreatePartiallyUpdatedGame(ws);
        string live = PackageInstaller.InPlaceReceiptDirectory(project);
        var backups = Snapshot(live);
        var game = Snapshot(ws.PathOf("game"));
        string obstruction = Path.Combine(project.DirectoryPath, "backups");
        File.WriteAllText(obstruction, "existing file");
        Assert.ThrowsAny<IOException>(() => PackageInstaller.AcceptExternalUpdate(project, ws.PathOf("game")));
        Assert.Equal("existing file", File.ReadAllText(obstruction));
        AssertSnapshot(backups, live);
        AssertSnapshot(game, ws.PathOf("game"));
    }

    [Fact]
    public void RetryingAfterRestoreBeforeArchivalKeepsExternalAndAlreadyRestoredFiles()
    {
        using var ws = new TempWorkspace();
        using var project = CreatePartiallyUpdatedGame(ws);
        string live = PackageInstaller.InPlaceReceiptDirectory(project);
        var backups = Snapshot(live);
        // Simulate interruption between restoring the remaining translation and moving the receipt.
        File.WriteAllBytes(ws.PathOf("game", "ui.json"), backups[Path.Combine("original", "ui.json")]);
        var game = Snapshot(ws.PathOf("game"));
        using var reopened = new ProjectStore(project.DirectoryPath);
        string archive = PackageInstaller.AcceptExternalUpdate(reopened, ws.PathOf("game"));
        AssertSnapshot(backups, archive);
        AssertSnapshot(game, ws.PathOf("game"));
        Assert.Equal(InPlaceInstallHealth.Absent, PackageInstaller.InspectInPlaceStatus(reopened).Health);
    }

    [Fact]
    public void ExternalUpdateKeepsModifiedAdditionsAndRemovesOnlyUnchangedInstallerAdditions()
    {
        using var ws = new TempWorkspace();
        using var project = CreateProject(ws);
        string package = Directory.CreateDirectory(ws.PathOf("package")).FullName;
        var changes = new List<PackageChange>();
        foreach (string name in new[] { "first.bin", "second.bin" })
        {
            File.WriteAllBytes(Path.Combine(package, name), [1, 2, 3]);
            changes.Add(new(name, "", Identity.Hash([1, 2, 3])));
        }
        File.WriteAllText(Path.Combine(package, "install.json"), JsonSerializer.Serialize(new InstallManifest(".", changes)));
        var install = PackageInstaller.InstallInPlace(project, package);
        var backups = Snapshot(install.ReceiptDirectory);
        File.WriteAllText(ws.PathOf("game", "first.bin"), "external");
        string archive = PackageInstaller.AcceptExternalUpdate(project, ws.PathOf("game"));
        Assert.Equal("external", File.ReadAllText(ws.PathOf("game", "first.bin")));
        Assert.False(File.Exists(ws.PathOf("game", "second.bin")));
        AssertSnapshot(backups, archive);
    }

    private static ProjectStore CreatePartiallyUpdatedGame(TempWorkspace ws)
    {
        var project = CreateProject(ws);
        string second = ws.PathOf("game", "menu.json");
        File.WriteAllText(second, """{"start":"Start game"}""");
        new ProjectService(project).Scan();
        var start = project.Units().Single(u => u.Locator == "/start");
        start.Target = "ابدأ اللعبة";
        project.Save(start, approve: true);
        var install = PackageInstaller.DeployInPlace(project, ws.PathOf("v1")).Install;
        Assert.Equal(2, install.Files);
        Assert.Contains("عودة", File.ReadAllText(ws.PathOf("game", "ui.json")));
        File.WriteAllText(second, """{"start":"Play now"}""");
        return project;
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

    [Fact]
    public void OrphanedLocaraPatchDiscoveryRemovalAndOptInReplaceWorkSafelyWithoutTouchingOriginals()
    {
        using var ws = new TempWorkspace();
        string gameDir = ws.PathOf("SyntheticUeGame");
        string paksDir = Path.Combine(gameDir, "MyGame", "Content", "Paks");
        Directory.CreateDirectory(paksDir);

        byte[] englishLocres = UnrealLocresFormat.Write(new UnrealLocresFormat.LocresDocument(3, [
            new UnrealLocresFormat.LocresNamespace(10u, "Game", [
                new UnrealLocresFormat.LocresEntry(20u, "Title", 30u, "Play Adventure")
            ])
        ]));
        byte[] dummyFont = [0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        string basePakPath = Path.Combine(paksDir, "MyGame-Windows.pak");
        UnrealPakCodec.WritePatchPak(basePakPath, "../../../", [
            new UnrealPakPatchFile("MyGame/Content/Localization/Game/en/Game.locres", englishLocres),
            new UnrealPakPatchFile("MyGame/Content/Fonts/MainFont.ufont", UnrealPakFormat.WrapUe5Ufont(dummyFont))
        ], targetVersion: 11);
        var originalSnapshot = Snapshot(gameDir);

        using var store = ProjectStore.Create(ws.PathOf("ue-proj"), "SyntheticUE", gameDir);
        var service = new ProjectService(store);
        Assert.Equal(1, service.Scan().Units);
        var unit = store.Units("Play Adventure").Single();
        unit.Target = "ابدأ المغامرة";
        store.Save(unit, approve: true);

        // Seed orphaned Locara patch files (matching current chunk + a stale legacy Locara_Arabic_P.pak + stale extra chunk)
        string currentPatchRel = "MyGame/Content/Paks/MyGame-Windows_Locara_P.pak";
        string legacyPatchRel = "MyGame/Content/Paks/Locara_Arabic_P.pak";
        string staleChunkRel = "MyGame/Content/Paks/pakchunk99_Locara_P.pak";
        File.WriteAllText(Path.Combine(gameDir, currentPatchRel), "old-locara-patch");
        File.WriteAllText(Path.Combine(gameDir, legacyPatchRel), "old-legacy-locara-patch");
        File.WriteAllText(Path.Combine(gameDir, staleChunkRel), "stale-chunk-patch");

        // 1. FindOrphanedLocaraPatches detects ONLY Locara patches (never base game .pak)
        Assert.True(PackageInstaller.IsLocaraPatchFilePath(currentPatchRel));
        Assert.True(PackageInstaller.IsLocaraPatchFilePath(legacyPatchRel));
        Assert.False(PackageInstaller.IsLocaraPatchFilePath("MyGame/Content/Paks/MyGame-Windows.pak"));
        Assert.False(PackageInstaller.IsLocaraPatchFilePath("MyGame/Content/Paks/OtherMod_P.pak"));

        var found = PackageInstaller.FindOrphanedLocaraPatches(gameDir);
        Assert.Equal(3, found.Count);
        Assert.Contains(currentPatchRel, found);
        Assert.Contains(legacyPatchRel, found);
        Assert.Contains(staleChunkRel, found);
        Assert.DoesNotContain("MyGame/Content/Paks/MyGame-Windows.pak", found);

        // InstallationOverview surfaces the orphaned patches when Health == Absent
        var overview = InstallationOverview.Read(store);
        Assert.Equal(InPlaceInstallHealth.Absent, overview.Inspection.Health);
        Assert.Equal(found, overview.OrphanedLocaraPatches);
        var settings = new ProjectSettings(store);
        settings.ScannedEngine = "unity";
        Assert.Empty(PackageInstaller.FindProjectPatches(settings, overview.Inspection, gameDir));
        settings.ScannedEngine = "unreal";
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.DeployReviewedInPlace(
            store, ws.PathOf("stale-list"), gameDir, [currentPatchRel], null, default));
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.RemoveReviewedPatches(
            store, gameDir, [currentPatchRel]));
        Assert.Equal(found, PackageInstaller.FindOrphanedLocaraPatches(gameDir));
        AssertNoStaging(store);

        // 2. RemoveOrphanedLocaraPatches refuses ANY non-Locara file (even if caller passes a base .pak!)
        Assert.Throws<InvalidOperationException>(() =>
            PackageInstaller.RemoveOrphanedLocaraPatches(gameDir, ["MyGame/Content/Paks/MyGame-Windows.pak"]));
        Assert.True(File.Exists(basePakPath));

        // Removing just one orphaned file deletes only that Locara patch
        Assert.Equal(1, PackageInstaller.RemoveOrphanedLocaraPatches(gameDir, [legacyPatchRel]));
        Assert.False(File.Exists(Path.Combine(gameDir, legacyPatchRel)));
        Assert.True(File.Exists(basePakPath));

        // 3. DeployInPlace with default replaceExistingLocaraPatches=false STILL fails closed (safety invariant preserved)
        Assert.Throws<IOException>(() =>
            PackageInstaller.DeployInPlace(store, ws.PathOf("out-fail"), final: true));
        AssertNoStaging(store);

        // 4. DeployInPlace with replaceExistingLocaraPatches=true replaces existing *_Locara_P.pak, cleans stale *_Locara_P.pak, and writes valid receipt
        var (build, install, updated) = PackageInstaller.DeployInPlace(
            store, ws.PathOf("out-ok"), final: true, replaceExistingLocaraPatches: true);
        Assert.False(updated);
        Assert.Equal(1, install.Files);
        Assert.False(install.PatchCleanupIncomplete);
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.RemoveReviewedPatches(
            store, gameDir, [currentPatchRel]));
        Assert.True(File.Exists(Path.Combine(gameDir, currentPatchRel)));
        Assert.False(File.Exists(Path.Combine(gameDir, staleChunkRel)));
        Assert.True(File.Exists(basePakPath));

        // 5. Subsequent Restore removes all installed *_Locara_P.pak files, returning game folder 100% original
        Assert.Equal(1, PackageInstaller.RestoreInPlace(store));
        AssertSnapshot(originalSnapshot, gameDir);
    }
}

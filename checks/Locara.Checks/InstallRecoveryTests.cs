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

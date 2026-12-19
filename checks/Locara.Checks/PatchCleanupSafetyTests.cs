using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class PatchCleanupSafetyTests
{
    private static readonly string[] Approved =
        ["A_Locara_P.pak", "B_Locara_P.pak", "C_Locara_P.pak"];

    [Fact]
    public void ReadOnlyPatchPreservesBatchAndAllowsRetry()
    {
        using var workspace = new TempWorkspace();
        Seed(workspace);
        string blocked = workspace.PathOf(Approved[1]);
        var attributes = File.GetAttributes(blocked);
        File.SetAttributes(blocked, attributes | FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() =>
                PackageInstaller.RemoveOrphanedLocaraPatches(workspace.Root, Approved));
            Assert.Equal(attributes | FileAttributes.ReadOnly, File.GetAttributes(blocked));
            AssertIntact(workspace);
        }
        finally
        {
            File.SetAttributes(blocked, attributes);
        }
        AssertRetry(workspace);
    }

    [Fact]
    public void WindowsSharingViolationRestoresEarlierPatchAndAllowsRetry()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var workspace = new TempWorkspace();
        Seed(workspace);
        using (File.Open(workspace.PathOf(Approved[1]), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Throws<IOException>(() =>
                PackageInstaller.RemoveOrphanedLocaraPatches(workspace.Root, Approved));
            AssertIntact(workspace);
        }
        AssertRetry(workspace);
    }

    [Fact]
    public void UnapprovedFilenamePreservesWholeBatch()
    {
        using var workspace = new TempWorkspace();
        Seed(workspace);

        Assert.Throws<InvalidOperationException>(() =>
            PackageInstaller.RemoveOrphanedLocaraPatches(workspace.Root, [Approved[0], "Base.pak", Approved[2]]));
        AssertIntact(workspace);
    }

    [Fact]
    public void LockedOldPatchAfterInstallKeepsNewReceiptAndAllOldPatches()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = new TempWorkspace();
        using var workspace = new TempWorkspace();
        Seed(game);
        string package = workspace.PathOf("package");
        Directory.CreateDirectory(package);
        string payload = Path.Combine(package, "Base.pak");
        File.WriteAllText(payload, "localized");
        var change = new PackageChange("Base.pak", PackageInstaller.FileHash(game.PathOf("Base.pak")),
            PackageInstaller.FileHash(payload));
        File.WriteAllText(Path.Combine(package, "install.json"), JsonSerializer.Serialize(
            new InstallManifest(".", [change])));
        using var project = ProjectStore.Create(workspace.PathOf("project"), "fixture", game.Root);
        var settings = new ProjectSettings(project) { ScannedEngine = "unreal" };
        settings.ScannedSource = settings.Source;

        using (File.Open(game.PathOf(Approved[1]), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var installation = PackageInstaller.InstallInPlace(project, package, replaceExistingLocaraPatches: true);
            Assert.True(installation.PatchCleanupIncomplete);
            Assert.Equal(InPlaceInstallHealth.Installed, PackageInstaller.InspectInPlaceStatus(project).Health);
            Assert.Equal("localized", File.ReadAllText(game.PathOf("Base.pak")));
            foreach (string approved in Approved)
                Assert.Equal(approved, File.ReadAllText(game.PathOf(approved)));
        }
        Assert.Equal(1, PackageInstaller.RestoreInPlace(project));
        AssertIntact(game);
    }

    private static void Seed(TempWorkspace workspace)
    {
        foreach (string approved in Approved)
            File.WriteAllText(workspace.PathOf(approved), approved);
        File.WriteAllText(workspace.PathOf("Base.pak"), "original");
        File.WriteAllText(workspace.PathOf("Unreviewed_Locara_P.pak"), "unreviewed");
    }

    private static void AssertIntact(TempWorkspace workspace)
    {
        foreach (string approved in Approved)
            Assert.Equal(approved, File.ReadAllText(workspace.PathOf(approved)));
        Assert.Equal(5, Directory.GetFiles(workspace.Root).Length);
        Assert.Equal("original", File.ReadAllText(workspace.PathOf("Base.pak")));
        Assert.Equal("unreviewed", File.ReadAllText(workspace.PathOf("Unreviewed_Locara_P.pak")));
    }

    private static void AssertRetry(TempWorkspace workspace)
    {
        Assert.Equal(3, PackageInstaller.RemoveOrphanedLocaraPatches(workspace.Root, Approved));
        Assert.Equal(0, PackageInstaller.RemoveOrphanedLocaraPatches(workspace.Root, Approved));
        Assert.Equal(2, Directory.GetFiles(workspace.Root).Length);
        Assert.Equal("original", File.ReadAllText(workspace.PathOf("Base.pak")));
        Assert.Equal("unreviewed", File.ReadAllText(workspace.PathOf("Unreviewed_Locara_P.pak")));
    }
}

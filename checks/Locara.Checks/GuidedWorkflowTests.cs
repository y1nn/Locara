using System.Text.Json;
using System.Text.Json.Nodes;
using Locara.Core;
using Locara.Desktop;
using Xunit;

namespace Locara.Checks;

public sealed class GuidedWorkflowTests
{
    private static ProjectStore CreateScannedProject(TempWorkspace ws, out string sourceDir)
    {
        sourceDir = Directory.CreateDirectory(ws.PathOf("source")).FullName;
        File.WriteAllText(Path.Combine(sourceDir, "ui.json"), """{"start":"Start game","quit":"Quit game"}""");
        var store = ProjectStore.Create(ws.PathOf("project"), "Synthetic", sourceDir, "generic");
        new ProjectService(store).Scan();
        foreach (var unit in store.Units())
        {
            unit.Target = unit.Source == "Start game" ? "ابدأ اللعب" : "خروج";
            store.Save(unit, approve: unit.Source == "Start game");
        }
        return store;
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(InPlaceInstallHealth.Absent, false)]
    [InlineData(InPlaceInstallHealth.VerifiedRestored, false)]
    [InlineData(InPlaceInstallHealth.Installed, false)]
    [InlineData(InPlaceInstallHealth.ModifiedExternally, true)]
    [InlineData(InPlaceInstallHealth.RecoveryRequired, true)]
    [InlineData(InPlaceInstallHealth.DifferentDestination, true)]
    public void NeedsRecoveryMatchesAllHealthStatesConsistently(InPlaceInstallHealth? health, bool expected)
    {
        Assert.Equal(expected, DeliveryGuide.NeedsRecovery(health));
        if (health is { } concrete)
        {
            var step = DeliveryGuide.Next(concrete, approved: 5, scanBlocked: false);
            Assert.Equal(expected, step == DeliveryStep.Recovery);
        }
    }

    [Theory]
    [InlineData("Source", false, false, false, false, "Scan")]
    [InlineData("Scan", false, false, false, false, "Scan")]
    [InlineData("Templates", false, false, false, false, "Scan")]
    [InlineData("Files", true, false, false, false, "Scan")]
    [InlineData("Scope", true, false, false, false, "Scope")]
    [InlineData("Translate", true, false, false, false, "Models")]
    [InlineData("ResumeTeam", true, false, false, false, "Models")]
    [InlineData("ResumeBatch", true, false, false, false, "Models")]
    [InlineData("Translate", false, false, false, false, "Translate")]
    [InlineData("ResumeTeam", false, false, false, false, "Translate")]
    [InlineData("ResumeBatch", false, false, false, false, "Translate")]
    [InlineData("Issues", false, false, false, false, "Review")]
    [InlineData("Drafts", true, false, false, false, "Review")]
    [InlineData("Deploy", false, false, false, false, "Preview")]
    [InlineData("Deploy", false, false, true, false, "Build")]
    [InlineData("Deploy", false, false, false, true, "Verify")]
    [InlineData("Deploy", false, false, true, true, "Verify")]
    public void GuidedPathCoversEveryRecommendedStep(
        string actionName, bool needsModel, bool recovery, bool previewOpened, bool hasOutput, string expectedStep)
    {
        var action = Enum.Parse<NextAction>(actionName);
        Assert.Equal(expectedStep, GuidedPath.Next(action, needsModel, recovery, previewOpened, hasOutput).ToString());
    }

    [Theory]
    [InlineData(InPlaceInstallHealth.ModifiedExternally)]
    [InlineData(InPlaceInstallHealth.RecoveryRequired)]
    [InlineData(InPlaceInstallHealth.DifferentDestination)]
    public void GuidedPathPrioritizesRecoveryForAllRecoveryHealthStatesEvenWithCurrentFinalOutput(InPlaceInstallHealth health)
    {
        Assert.True(DeliveryGuide.NeedsRecovery(health));
        foreach (var action in Enum.GetValues<NextAction>())
        {
            Assert.Equal(
                GuidedStep.Recovery,
                GuidedPath.Next(action, needsModel: false, DeliveryGuide.NeedsRecovery(health), previewOpened: true, hasOutput: true));
        }
    }

    [Fact]
    public void HasCurrentFinalOutputDistinguishesValidFinalBuildsFromPreviewDiagnosticLegacyStaleAndDamagedOutputs()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, out _);
        var service = new ProjectService(store);

        Assert.False(service.HasCurrentFinalOutput());
        Assert.Throws<OperationCanceledException>(() => service.HasCurrentFinalOutput(cancellation: new CancellationToken(true)));

        // Unrelated directory
        string unrelated = Directory.CreateDirectory(ws.PathOf("unrelated")).FullName;
        File.WriteAllText(Path.Combine(unrelated, "readme.txt"), "unrelated");
        store.LastOutput = unrelated;
        Assert.False(service.HasCurrentFinalOutput());

        // XUnity export
        store.LastOutput = service.ExportXUnityAutoTranslator(ws.PathOf("xunity-out")).OutputDirectory;
        Assert.False(service.HasCurrentFinalOutput());

        // Diagnostic build
        store.LastOutput = service.BuildDiagnostic(ws.PathOf("diag-out")).Package.Directory;
        Assert.False(service.HasCurrentFinalOutput());

        // Preview-only build
        string previewDir = service.Build(ws.PathOf("preview-out"), final: false).Directory;
        store.LastOutput = previewDir;
        Assert.False(service.HasCurrentFinalOutput());

        // V1 preview manifest fixture (no Settings field, Final == false)
        string v1PreviewManifestPath = Path.Combine(previewDir, "manifest.json");
        var v1Node = JsonNode.Parse(File.ReadAllText(v1PreviewManifestPath))!;
        v1Node["verification"]!["Version"] = 1;
        ((JsonObject)v1Node["verification"]!).Remove("Settings");
        File.WriteAllText(v1PreviewManifestPath, v1Node.ToJsonString());
        Assert.False(service.HasCurrentFinalOutput());

        // Legacy {} manifest
        File.WriteAllText(v1PreviewManifestPath, "{}");
        Assert.False(service.HasCurrentFinalOutput());

        // Current valid final build
        string finalDir = service.Build(ws.PathOf("final-out"), final: true).Directory;
        store.LastOutput = finalDir;
        Assert.True(service.HasCurrentFinalOutput());
        using (var readOnly = ProjectStore.OpenReadOnly(store.DirectoryPath))
            Assert.True(new ProjectService(readOnly).HasCurrentFinalOutput());

        // Tampered payload file -> false
        string payloadFile = Path.Combine(finalDir, "resources", "ui.json");
        byte[] validPayload = File.ReadAllBytes(payloadFile);
        File.WriteAllBytes(payloadFile, [0xff]);
        Assert.False(service.HasCurrentFinalOutput());
        File.WriteAllBytes(payloadFile, validPayload);
        Assert.True(service.HasCurrentFinalOutput());

        // Missing payload file -> false
        File.Delete(payloadFile);
        Assert.False(service.HasCurrentFinalOutput());
        File.WriteAllBytes(payloadFile, validPayload);
        Assert.True(service.HasCurrentFinalOutput());

        // Malformed install.json -> false
        string installJsonPath = Path.Combine(finalDir, "install.json");
        string validInstallJson = File.ReadAllText(installJsonPath);
        File.WriteAllText(installJsonPath, "{");
        Assert.False(service.HasCurrentFinalOutput());
        File.WriteAllText(installJsonPath, validInstallJson);
        Assert.True(service.HasCurrentFinalOutput());

        // Malformed manifest.json -> false
        string manifestPath = Path.Combine(finalDir, "manifest.json");
        string validManifest = File.ReadAllText(manifestPath);
        File.WriteAllText(manifestPath, "{");
        Assert.False(service.HasCurrentFinalOutput());
        File.WriteAllText(manifestPath, validManifest);
        Assert.True(service.HasCurrentFinalOutput());

        // Stale final build after build-affecting setting change
        var settings = new ProjectSettings(store);
        settings.IncludeClassicUnityRtlPlugin = true;
        Assert.False(service.HasCurrentFinalOutput());
        settings.IncludeClassicUnityRtlPlugin = false;
        Assert.True(service.HasCurrentFinalOutput());

        // Stale final build after unit approval edit
        var approved = store.Units().Single(u => u.Status == "approved");
        approved.Target = "ابدأ الآن";
        store.Save(approved, approve: true);
        Assert.False(service.HasCurrentFinalOutput());
    }

    [Fact]
    public void HasCurrentFinalOutputAcceptsCurrentRoutedFinalBuild()
    {
        using var ws = new TempWorkspace();
        string source = Directory.CreateDirectory(ws.PathOf("source")).FullName;
        Directory.CreateDirectory(Path.Combine(source, "en"));
        Directory.CreateDirectory(Path.Combine(source, "fr"));
        File.WriteAllText(Path.Combine(source, "en", "ui.json"), """{"play":"Play"}""");
        File.WriteAllText(Path.Combine(source, "fr", "ui.json"), """{"play":"Jouer"}""");

        using var store = ProjectStore.Create(ws.PathOf("project"), "Routed", source, "generic");
        new ProjectSettings(store).TargetLanguageSlot = "fr";
        var service = new ProjectService(store);
        service.Scan();
        var unit = Assert.Single(store.Units());
        unit.Target = "العب";
        store.Save(unit, approve: true);

        store.LastOutput = service.Build(ws.PathOf("routed-final"), final: true).Directory;
        using var readOnly = ProjectStore.OpenReadOnly(store.DirectoryPath);
        Assert.True(new ProjectService(readOnly).HasCurrentFinalOutput());
    }

    [Fact]
    public void InspectInPlaceStatusTriggersRecoveryWithoutModifyingExternalFiles()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, out string sourceDir);
        var service = new ProjectService(store);
        store.LastOutput = service.Build(ws.PathOf("final-out"), final: true).Directory;
        Assert.True(service.HasCurrentFinalOutput());

        var deployed = PackageInstaller.DeployInPlace(project: store, outputDirectory: ws.PathOf("deploy-out"));
        string installedFile = Path.Combine(sourceDir, "ui.json");

        // 1. ModifiedExternally: external file change triggers recovery & leaves file untouched
        string externalContent = """{"start":"Updated externally","quit":"Quit"}""";
        File.WriteAllText(installedFile, externalContent);
        string externalHash = Identity.Hash(File.ReadAllBytes(installedFile));

        using (var readOnly = ProjectStore.OpenReadOnly(store.DirectoryPath))
        {
            var inspection = PackageInstaller.InspectInPlaceStatus(readOnly);
            Assert.Equal(InPlaceInstallHealth.ModifiedExternally, inspection.Health);
            Assert.True(DeliveryGuide.NeedsRecovery(inspection.Health));
            Assert.Equal(GuidedStep.Recovery, GuidedPath.Next(
                NextAction.Deploy, needsModel: false,
                DeliveryGuide.NeedsRecovery(inspection.Health), previewOpened: true,
                new ProjectService(readOnly).HasCurrentFinalOutput()));
        }
        Assert.Equal(externalContent, File.ReadAllText(installedFile));
        Assert.Equal(externalHash, Identity.Hash(File.ReadAllBytes(installedFile)));

        // 2. DifferentDestination: changing source path triggers DifferentDestination & leaves files untouched
        string otherSource = Directory.CreateDirectory(ws.PathOf("other-source")).FullName;
        File.WriteAllText(Path.Combine(otherSource, "ui.json"), """{"start":"Other"}""");
        store.ChangeSource(otherSource, relocated: false);
        using (var readOnly = ProjectStore.OpenReadOnly(store.DirectoryPath))
        {
            var inspection = PackageInstaller.InspectInPlaceStatus(readOnly);
            Assert.Equal(InPlaceInstallHealth.DifferentDestination, inspection.Health);
            Assert.True(DeliveryGuide.NeedsRecovery(inspection.Health));
            Assert.Equal(GuidedStep.Recovery, GuidedPath.Next(
                NextAction.Deploy, needsModel: false,
                DeliveryGuide.NeedsRecovery(inspection.Health), previewOpened: true, hasOutput: true));
        }
        Assert.Equal(externalContent, File.ReadAllText(installedFile));

        // 3. RecoveryRequired: missing receipt with leftover original backup files
        File.Delete(Path.Combine(deployed.Install.ReceiptDirectory, "receipt.json"));
        using (var readOnly = ProjectStore.OpenReadOnly(store.DirectoryPath))
        {
            var inspection = PackageInstaller.InspectInPlaceStatus(readOnly);
            Assert.Equal(InPlaceInstallHealth.RecoveryRequired, inspection.Health);
            Assert.True(DeliveryGuide.NeedsRecovery(inspection.Health));
            Assert.Equal(GuidedStep.Recovery, GuidedPath.Next(
                NextAction.Deploy, needsModel: false,
                DeliveryGuide.NeedsRecovery(inspection.Health), previewOpened: true, hasOutput: true));
        }
        Assert.Equal(externalContent, File.ReadAllText(installedFile));
    }
}

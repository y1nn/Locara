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

    [Fact]
    public void DisplayGroupsDigestIsDeterministicAcrossInsertionOrders()
    {
        var g1 = new DisplayGroups
        {
            Fonts = new()
            {
                [DisplayGroup.General] = "builtin:noto-sans-regular",
                [DisplayGroup.Interface] = "builtin:amiri-regular",
                [DisplayGroup.Symbols] = DisplayGroups.Preserve
            },
            Text = new()
            {
                [DisplayGroup.Dialogue] = UnrealDisplayMode.Shape,
                [DisplayGroup.Subtitles] = UnrealDisplayMode.Logical,
                [DisplayGroup.RichText] = UnrealDisplayMode.AnchorLeft
            },
            Slots = new()
            {
                ["a/ui.ttf"] = "builtin:ibm-plex-medium",
                ["z/sub.ttf"] = "builtin:amiri-bold",
                ["m/hud.ttf"] = DisplayGroups.Preserve
            }
        };
        var g2 = new DisplayGroups
        {
            Fonts = new()
            {
                [DisplayGroup.Symbols] = DisplayGroups.Preserve,
                [DisplayGroup.Interface] = "builtin:amiri-regular",
                [DisplayGroup.General] = "builtin:noto-sans-regular"
            },
            Text = new()
            {
                [DisplayGroup.RichText] = UnrealDisplayMode.AnchorLeft,
                [DisplayGroup.Subtitles] = UnrealDisplayMode.Logical,
                [DisplayGroup.Dialogue] = UnrealDisplayMode.Shape
            },
            Slots = new()
            {
                ["m/hud.ttf"] = DisplayGroups.Preserve,
                ["z/sub.ttf"] = "builtin:amiri-bold",
                ["a/ui.ttf"] = "builtin:ibm-plex-medium"
            }
        };

        Assert.NotNull(g1.Digest);
        Assert.Equal(64, g1.Digest!.Length);
        Assert.Equal(g1.Digest, g2.Digest);

        using var ws = new TempWorkspace();
        using (var project = Fixture(ws))
        {
            g1.Save(project);
            project.LastOutput = new ProjectService(project).Build(ws.PathOf("out"), final: true).Directory;
        }
        using (var writer = new ProjectStore(ws.PathOf("project")))
            g2.Save(writer);

        using var reader = ProjectStore.OpenReadOnly(ws.PathOf("project"));
        var service = new ProjectService(reader);
        Assert.False(service.VerifyOutput(reader.LastOutput).Stale);
        Assert.True(service.HasCurrentFinalOutput());
    }

    [Fact]
    public void BuildAffectingSettingsChangesInvalidateVerificationAndHasCurrentFinalOutput()
    {
        void AssertInvalidatesAfterBuild(Action<ProjectStore> mutateSetting)
        {
            using var ws = new TempWorkspace();
            string outDir;
            using (var project = Fixture(ws))
            {
                foreach (var u in project.Units())
                {
                    u.Target = "معتمد";
                    project.Save(u, approve: true);
                }
                var service = new ProjectService(project);
                outDir = service.Build(ws.PathOf("out"), final: true).Directory;
                project.LastOutput = outDir;
                Assert.False(service.VerifyOutput(outDir).Stale);
                Assert.True(service.HasCurrentFinalOutput());
                mutateSetting(project);
            }

            using var read = ProjectStore.OpenReadOnly(ws.PathOf("project"));
            var readService = new ProjectService(read);
            var verified = readService.VerifyOutput(outDir);
            Assert.True(verified.Stale);
            Assert.Equal(OutputCheck.Passed, verified.ReadBack);
            Assert.Equal(OutputCheck.Review, verified.ApprovedIds);
            Assert.False(readService.HasCurrentFinalOutput());
            Assert.False(ProjectEvidence.Capture(ws.PathOf("project")).CanObserve);
        }

        AssertInvalidatesAfterBuild(p => new ProjectSettings(p).TargetLanguageSlot = "fr");
        AssertInvalidatesAfterBuild(p => new ProjectSettings(p).GettextPoTarget = "export-ar");
        AssertInvalidatesAfterBuild(p => new ProjectSettings(p).GameMakerShapeArabic = true);
        AssertInvalidatesAfterBuild(p => new ProjectSettings(p).IncludeClassicUnityRtlPlugin = true);
        AssertInvalidatesAfterBuild(p => new ProjectSettings(p).DisplayFont = "builtin:amiri-regular");
        AssertInvalidatesAfterBuild(p => new ProjectSettings(p).SaveUnityDisplayOptions(
            new UnityArabicDisplayOptions("40", 0.80f, true, false)));
        AssertInvalidatesAfterBuild(p => new ProjectSettings(p).SaveUnityDisplayOptions(
            new UnityArabicDisplayOptions("auto", 1.15f, true, false)));
        AssertInvalidatesAfterBuild(p => new ProjectSettings(p).SaveUnityDisplayOptions(
            new UnityArabicDisplayOptions("auto", 0.80f, false, false)));
        AssertInvalidatesAfterBuild(p => new ProjectSettings(p).SaveUnityDisplayOptions(
            new UnityArabicDisplayOptions("auto", 0.80f, true, true)));
        AssertInvalidatesAfterBuild(p => new DisplayGroups { Fonts = { [DisplayGroup.Interface] = "builtin:amiri-bold" } }.Save(p));
        AssertInvalidatesAfterBuild(p => new DisplayGroups { Text = { [DisplayGroup.Dialogue] = UnrealDisplayMode.Shape } }.Save(p));
        AssertInvalidatesAfterBuild(p => new DisplayGroups { Slots = { ["fonts/sub.ttf"] = "builtin:ibm-plex-bold" } }.Save(p));
    }

    [Fact]
    public void UnrealDisplaySettingsAndScopedOverridesInvalidateVerification()
    {
        void AssertUnrealMutation(Action<ProjectStore, Unit> mutate)
        {
            using var ws = new TempWorkspace();
            string paks = Directory.CreateDirectory(ws.PathOf("game", "Demo", "Content", "Paks")).FullName;
            byte[] locres = UnrealLocresFormat.Write(new UnrealLocresFormat.LocresDocument(3, [
                new UnrealLocresFormat.LocresNamespace(10u, "UI", [new UnrealLocresFormat.LocresEntry(100u, "Start", 101u, "Play now")])
            ]));
            UnrealPakCodec.WritePatchPak(Path.Combine(paks, "Demo-Windows.pak"), "../../../", [
                new UnrealPakPatchFile("Demo/Content/Localization/Game/en/Game.locres", locres)
            ], targetVersion: 11);

            Unit unit;
            string outDir;
            using (var store = ProjectStore.Create(ws.PathOf("project"), "UE", ws.PathOf("game")))
            {
                var service = new ProjectService(store);
                service.Scan();
                unit = Assert.Single(store.Units());
                unit.Target = "ابدأ اللعب";
                store.Save(unit, approve: true);
                new ProjectSettings(store).SaveUnrealDisplayOptions(new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeSubtitles, false));
                outDir = service.Build(ws.PathOf("out"), final: true).Directory;
                store.LastOutput = outDir;
                Assert.True(service.HasCurrentFinalOutput());
                mutate(store, unit);
            }

            using var read = ProjectStore.OpenReadOnly(ws.PathOf("project"));
            var readService = new ProjectService(read);
            var verified = readService.VerifyOutput(outDir);
            Assert.True(verified.Stale);
            Assert.Equal(OutputCheck.Passed, verified.ReadBack);
            Assert.Equal(OutputCheck.Review, verified.ApprovedIds);
            Assert.False(readService.HasCurrentFinalOutput());
        }

        AssertUnrealMutation((s, _) => new ProjectSettings(s).SaveUnrealDisplayOptions(
            new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeAll, false)));
        AssertUnrealMutation((s, _) => new ProjectSettings(s).SaveUnrealDisplayOptions(
            new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeSubtitles, true)));
        AssertUnrealMutation((s, _) => new ProjectSettings(s).SaveUnrealDisplayOptions(
            new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeSubtitles, false) { AutoDetect = true }));
        AssertUnrealMutation((s, u) => new ProjectSettings(s).SetUnrealDisplayModes([u.Id], UnrealDisplayMode.Shape));
    }

    [Fact]
    public void LegacyV1VerifiesCleanlyWhileTamperedV2SettingsFailsBuild()
    {
        using var ws = new TempWorkspace();
        string outDir;
        using (var project = Fixture(ws))
        {
            foreach (var u in project.Units())
            {
                u.Target = "معتمد";
                project.Save(u, approve: true);
            }
            var service = new ProjectService(project);
            outDir = service.Build(ws.PathOf("out"), final: true).Directory;
            project.LastOutput = outDir;
        }

        string manifestPath = Path.Combine(outDir, "manifest.json");
        string originalManifest = File.ReadAllText(manifestPath);
        var doc = JsonNode.Parse(originalManifest)!.AsObject();
        var verification = doc["verification"]!.AsObject();
        Assert.Equal(2, verification["Version"]!.GetValue<int>());
        string settingsHash = verification["Settings"]!.GetValue<string>();
        Assert.Equal(64, settingsHash.Length);

        // Legacy v1 final manifest (Version = 1, no Settings) verifies cleanly
        verification["Version"] = 1;
        verification.Remove("Settings");
        File.WriteAllText(manifestPath, doc.ToJsonString());
        using (var read = ProjectStore.OpenReadOnly(ws.PathOf("project")))
        {
            var svc = new ProjectService(read);
            var v1 = svc.VerifyOutput(outDir);
            Assert.Equal(OutputCheck.Passed, v1.Build);
            Assert.Equal(OutputCheck.Passed, v1.ReadBack);
            Assert.False(v1.Stale);
            Assert.True(svc.HasCurrentFinalOutput());
        }

        // Tampered v2: missing Settings -> Build == Failed
        verification["Version"] = 2;
        File.WriteAllText(manifestPath, doc.ToJsonString());
        using (var read = ProjectStore.OpenReadOnly(ws.PathOf("project")))
        {
            var svc = new ProjectService(read);
            Assert.Equal(OutputCheck.Failed, svc.VerifyOutput(outDir).Build);
            Assert.False(svc.HasCurrentFinalOutput());
        }

        // Tampered v2: malformed Settings -> Build == Failed
        verification["Settings"] = "not-a-valid-hash";
        File.WriteAllText(manifestPath, doc.ToJsonString());
        using (var read = ProjectStore.OpenReadOnly(ws.PathOf("project")))
        {
            var svc = new ProjectService(read);
            Assert.Equal(OutputCheck.Failed, svc.VerifyOutput(outDir).Build);
            Assert.False(svc.HasCurrentFinalOutput());
        }
    }

    [Fact]
    public void ManifestExcludesSecretsLocalPathsCustomFontPathsAndRawUnitText()
    {
        using var ws = new TempWorkspace();
        string paks = Directory.CreateDirectory(ws.PathOf("game", "Demo", "Content", "Paks")).FullName;
        byte[] locres = UnrealLocresFormat.Write(new UnrealLocresFormat.LocresDocument(3, [
            new UnrealLocresFormat.LocresNamespace(10u, "UI", [new UnrealLocresFormat.LocresEntry(100u, "SecretKey", 101u, "Secret source phrase XYZ")])
        ]));
        UnrealPakCodec.WritePatchPak(Path.Combine(paks, "Demo-Windows.pak"), "../../../", [
            new UnrealPakPatchFile("Demo/Content/Localization/Game/en/Game.locres", locres)
        ], targetVersion: 11);

        string customFontPath = ws.PathOf("custom-private-fonts", "MySecretCustomFont.ttf");
        Directory.CreateDirectory(Path.GetDirectoryName(customFontPath)!);
        File.WriteAllBytes(customFontPath, ArabicFontCatalog.ResolveBilingual(null).Bytes);
        const string aesHex = "00112233445566778899AABBCCDDEEFF00112233445566778899AABBCCDDEEFF";

        string outDir;
        using (var store = ProjectStore.Create(ws.PathOf("project"), "Privacy", ws.PathOf("game")))
        {
            var settings = new ProjectSettings(store)
            {
                UnrealAesKey = aesHex,
                DisplayFont = customFontPath
            };
            var service = new ProjectService(store);
            service.Scan();
            var unit = Assert.Single(store.Units());
            unit.Target = "نص سري خاص";
            store.Save(unit, approve: true);
            outDir = service.Build(ws.PathOf("out"), final: true).Directory;
        }

        string manifestText = File.ReadAllText(Path.Combine(outDir, "manifest.json"));
        Assert.DoesNotContain(aesHex, manifestText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ws.PathOf("custom-private-fonts"), manifestText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(customFontPath, manifestText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Secret source phrase XYZ", manifestText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("نص سري خاص", manifestText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HasCurrentFinalOutputCoversValidAndInvalidStates()
    {
        using var ws = new TempWorkspace();
        string source = Directory.CreateDirectory(ws.PathOf("source")).FullName;
        File.WriteAllText(Path.Combine(source, "ui.json"), """{"back":"Go back"}""");
        using var project = ProjectStore.Create(ws.PathOf("project"), "Synthetic", source, "generic");
        var service = new ProjectService(project);
        Assert.False(service.HasCurrentFinalOutput()); // null/empty LastOutput

        service.Scan();
        var unit = Assert.Single(project.Units());
        unit.Target = "عودة";
        project.Save(unit, approve: false);

        // Preview build -> false
        string previewDir = service.Build(ws.PathOf("preview-out"), final: false).Directory;
        project.LastOutput = previewDir;
        Assert.False(service.HasCurrentFinalOutput());

        // Diagnostic build -> false
        var sample = service.DiagnosticSamples().Single();
        string diagDir = service.BuildDiagnostic(ws.PathOf("diag-out"), [sample.Id]).Package.Directory;
        Assert.False(service.HasCurrentFinalOutput(diagDir));

        // XUnity export -> false
        string xunityDir = ws.PathOf("xunity-out");
        service.ExportXUnityAutoTranslator(xunityDir, final: true);
        Assert.False(service.HasCurrentFinalOutput(xunityDir));

        // Missing folder -> false
        Assert.False(service.HasCurrentFinalOutput(ws.PathOf("does-not-exist")));

        // Approve & build final -> true
        project.Save(unit, approve: true);
        string finalDir = service.Build(ws.PathOf("final-out"), final: true).Directory;
        project.LastOutput = finalDir;
        Assert.True(service.HasCurrentFinalOutput());
        Assert.Throws<OperationCanceledException>(() => service.HasCurrentFinalOutput(cancellation: new CancellationToken(true)));

        // Legacy v1 preview manifest -> false
        string manifestPath = Path.Combine(finalDir, "manifest.json");
        string validManifest = File.ReadAllText(manifestPath);
        var v1Preview = JsonNode.Parse(validManifest)!.AsObject();
        v1Preview["mode"] = "preview";
        v1Preview["verification"]!["Version"] = 1;
        v1Preview["verification"]!["Final"] = false;
        v1Preview["verification"]!.AsObject().Remove("Settings");
        File.WriteAllText(manifestPath, v1Preview.ToJsonString());
        Assert.False(service.HasCurrentFinalOutput());

        // Legacy {} manifest -> false
        File.WriteAllText(manifestPath, "{}");
        Assert.False(service.HasCurrentFinalOutput());

        // Malformed manifest.json -> false
        File.WriteAllText(manifestPath, "{");
        Assert.False(service.HasCurrentFinalOutput());

        // Malformed install.json -> false
        File.WriteAllText(manifestPath, validManifest);
        string installPath = Path.Combine(finalDir, "install.json");
        string validInstall = File.ReadAllText(installPath);
        File.WriteAllText(installPath, "{");
        Assert.False(service.HasCurrentFinalOutput());

        // Missing / tampered payload -> false
        File.WriteAllText(installPath, validInstall);
        string payloadFile = Path.Combine(finalDir, "resources", "ui.json");
        byte[] validPayload = File.ReadAllBytes(payloadFile);
        File.WriteAllText(payloadFile, """{"back":"تم العبث"}""");
        Assert.False(service.HasCurrentFinalOutput());
        File.Delete(payloadFile);
        Assert.False(service.HasCurrentFinalOutput());

        // Restore valid payload -> true, then edit unit -> stale -> false
        File.WriteAllBytes(payloadFile, validPayload);
        Assert.True(service.HasCurrentFinalOutput());
        unit.Target = "عودة محدثة";
        project.Save(unit, approve: true);
        Assert.False(service.HasCurrentFinalOutput());

        // Routed final build -> true
        using (var routedWs = new TempWorkspace())
        {
            string rSrc = Directory.CreateDirectory(routedWs.PathOf("app")).FullName;
            Directory.CreateDirectory(Path.Combine(rSrc, "localization", "en"));
            Directory.CreateDirectory(Path.Combine(rSrc, "localization", "fr"));
            File.WriteAllText(Path.Combine(rSrc, "localization", "en", "ui.json"), """{"play":"Play"}""");
            File.WriteAllText(Path.Combine(rSrc, "localization", "fr", "ui.json"), """{"play":"Jouer"}""");
            using var rStore = ProjectStore.Create(routedWs.PathOf("proj"), "Routed", rSrc, "generic");
            new ProjectSettings(rStore).TargetLanguageSlot = "fr";
            var rSvc = new ProjectService(rStore);
            rSvc.Scan();
            var rUnit = Assert.Single(rStore.Units());
            rUnit.Target = "ابدأ";
            rStore.Save(rUnit, approve: true);
            rStore.LastOutput = rSvc.Build(routedWs.PathOf("out"), final: true).Directory;
            Assert.True(rSvc.HasCurrentFinalOutput());
        }

        // Transformed final build (Unreal ModeAll) -> true
        using (var ueWs = new TempWorkspace())
        {
            string paks = Directory.CreateDirectory(ueWs.PathOf("game", "Demo", "Content", "Paks")).FullName;
            byte[] locres = UnrealLocresFormat.Write(new UnrealLocresFormat.LocresDocument(3, [
                new UnrealLocresFormat.LocresNamespace(10u, "UI", [new UnrealLocresFormat.LocresEntry(100u, "Start", 101u, "Play now")])
            ]));
            UnrealPakCodec.WritePatchPak(Path.Combine(paks, "Demo-Windows.pak"), "../../../", [
                new UnrealPakPatchFile("Demo/Content/Localization/Game/en/Game.locres", locres)
            ], targetVersion: 11);
            using var ueStore = ProjectStore.Create(ueWs.PathOf("proj"), "UE", ueWs.PathOf("game"));
            var ueSvc = new ProjectService(ueStore);
            ueSvc.Scan();
            new ProjectSettings(ueStore).SaveUnrealDisplayOptions(new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeAll));
            var ueUnit = Assert.Single(ueStore.Units());
            ueUnit.Target = "ابدأ اللعب";
            ueStore.Save(ueUnit, approve: true);
            ueStore.LastOutput = ueSvc.Build(ueWs.PathOf("out"), final: true).Directory;
            Assert.True(ueSvc.HasCurrentFinalOutput());
        }
    }
}

using Locara.Core;
using Locara.Desktop;
using Xunit;

namespace Locara.Checks;

public sealed class ProjectEvidenceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SeparatesDraftsApprovalQualityPackageAndHumanObservation(bool final)
    {
        using var ws = new TempWorkspace();
        string project = ws.PathOf("private-project");
        string source = Directory.CreateDirectory(ws.PathOf("private-app")).FullName;
        File.WriteAllText(Path.Combine(source, "private-ui.json"),
            """{"start":"Secret phrase","stop":"Quit game","last":"Unknown line"}""");
        using (var store = ProjectStore.Create(project, "Private title", source, "generic"))
        {
            var service = new ProjectService(store);
            service.Scan();
            foreach (var row in store.Units().Where(x => x.Source != "Unknown line"))
            {
                row.Target = row.Source == "Secret phrase" ? "ابدأ" : "غادر";
                store.Save(row, approve: row.Source == "Secret phrase");
            }
            var before = ProjectEvidence.Capture(project);
            Assert.Null(before.Output);
            Assert.False(before.CanObserve);
            Assert.Contains("Manual appearance · untested", before.Render(false, AppearanceObservation.LooksCorrect));
            store.LastOutput = service.Build(ws.PathOf("out"), final).Directory;
        }
        var report = ProjectEvidence.Capture(project, ScanCoverageMode.Deep);
        Assert.True(report.CanObserve);
        Assert.Equal(new DraftEvidence(3, 2, 1, 1, null), report.Drafts);
        Assert.NotNull(report.Quality);
        Assert.True(report.Coverage is { SavedScan: true, Inspected: > 0, Keys: 3 });
        Assert.Equal(final ? 1 : 2, report.Output!.Matched);
        Assert.Equal(final, report.Output.Final);
        Assert.Equal(OutputCheck.Untested, report.Output.Runtime);
        Assert.Contains("Manual appearance · untested", report.Render(false));
        Assert.Contains("issues observed", report.Render(false, AppearanceObservation.IssuesObserved));
        Assert.Contains("توجد مشكلات", report.Render(true, AppearanceObservation.IssuesObserved));
        Assert.Contains("still requires human review", report.Render(false));
        Assert.Contains("unknown", report.Render(false));
        Assert.Contains(report.Output.ManifestSha256!, report.Render(false));
        foreach (var secret in new[] { "private", source, "Secret phrase", "ابدأ", "Quit game", "غادر" })
            Assert.DoesNotContain(secret, report.Render(false) + report.Render(true), StringComparison.OrdinalIgnoreCase);
        using (var store = new ProjectStore(project))
        {
            var row = store.Units().Single(x => x.Status == "approved");
            row.Target = "ابدأ الآن";
            store.Save(row, approve: true);
        }
        var stale = ProjectEvidence.Capture(project);
        Assert.True(stale.Output!.Stale);
        Assert.False(stale.CanObserve);
        Assert.DoesNotContain("looks correct", stale.Render(false, AppearanceObservation.LooksCorrect));
        File.WriteAllText(ws.PathOf("out", "manifest.json"), "{}");
        var legacy = ProjectEvidence.Capture(project);
        Assert.Equal(OutputCheck.Untested, legacy.Output!.Build);
        Assert.False(legacy.CanObserve);
        File.WriteAllText(ws.PathOf("out", "manifest.json"), "{");
        Assert.Equal(OutputCheck.Failed, ProjectEvidence.Capture(project).Output!.Build);
    }

    [Fact]
    public void DoesNotAttributeOldUnitsToNewSourceOrTreatNoScanAsZeroIssues()
    {
        using var ws = new TempWorkspace();
        var project = ws.PathOf("project");
        string source = Directory.CreateDirectory(ws.PathOf("source")).FullName;
        File.WriteAllText(Path.Combine(source, "ui.json"), """{"hello":"Hello there"}""");
        using var store = ProjectStore.Create(project, "Synthetic", source, "generic");
        Assert.Null(ProjectEvidence.Capture(project).Quality);
        new ProjectService(store).Scan();
        Assert.Equal(1, ProjectEvidence.Capture(project).Drafts!.Pending);
        var settings = new ProjectSettings(store) { Source = ws.PathOf("missing") };
        var snapshot = ProjectEvidence.Capture(project);
        Assert.Null(snapshot.Drafts);
        Assert.Null(snapshot.Quality);
        Assert.False(snapshot.CanObserve);
        Assert.Contains("No saved scan", snapshot.Render(false));
        settings.Source = "";
        Assert.Null(ProjectEvidence.Capture(project).Coverage);
        Assert.Throws<OperationCanceledException>(() => ProjectEvidence.Capture(project, cancellation: new(true)));
    }

    [Fact]
    public void PresetDefaultAndSavedChoicesSurviveReopen()
    {
        using var ws = new TempWorkspace();
        var project = ws.PathOf("project");
        using (var store = ProjectStore.Create(project, "Synthetic", Directory.CreateDirectory(ws.PathOf("source")).FullName, "generic"))
            Assert.True(new TranslationTeam(store).Settings is { FastMode: false, SmartReview: true });
        foreach (var choice in new[] { new TeamSettings(FastMode: true), new TeamSettings(), new TeamSettings(SmartReview: true) })
        {
            using (var writer = new ProjectStore(project)) new TranslationTeam(writer).Settings = choice;
            using var reader = ProjectStore.OpenReadOnly(project);
            Assert.Equal(choice, new TranslationTeam(reader).Settings);
        }
    }

    [Fact]
    public void GuidedPathPrioritizesRecoveryAndDoesNotHideManualWork()
    {
        Assert.Equal(GuidedStep.Recovery, GuidedPath.Next(NextAction.Deploy, false, true, true, true));
        Assert.Equal(GuidedStep.Scan, GuidedPath.Next(NextAction.Files, true, false, false, false));
        Assert.Equal(GuidedStep.Scope, GuidedPath.Next(NextAction.Scope, true, false, false, false));
        Assert.Equal(GuidedStep.Models, GuidedPath.Next(NextAction.Translate, true, false, false, false));
        Assert.Equal(GuidedStep.Translate, GuidedPath.Next(NextAction.ResumeTeam, false, false, false, false));
        Assert.Equal(GuidedStep.Review, GuidedPath.Next(NextAction.Drafts, true, false, false, false));
        Assert.Equal(GuidedStep.Preview, GuidedPath.Next(NextAction.Deploy, false, false, false, false));
        Assert.Equal(GuidedStep.Build, GuidedPath.Next(NextAction.Deploy, false, false, true, false));
        Assert.Equal(GuidedStep.Verify, GuidedPath.Next(NextAction.Deploy, false, false, true, true));
    }

    [Fact]
    public void AllowsObservationForRoutedTransformedAndBinaryBuildsWithoutPromotingChecks()
    {
        // 1. Routed build (TargetLanguageSlot)
        using (var ws = new TempWorkspace())
        {
            string source = Directory.CreateDirectory(ws.PathOf("routed-app")).FullName;
            Directory.CreateDirectory(Path.Combine(source, "localization", "en"));
            Directory.CreateDirectory(Path.Combine(source, "localization", "fr"));
            File.WriteAllText(Path.Combine(source, "localization", "en", "ui.json"), """{"start":"Play"}""");
            File.WriteAllText(Path.Combine(source, "localization", "fr", "ui.json"), """{"start":"Jouer"}""");

            string project = ws.PathOf("routed-proj");
            using (var store = ProjectStore.Create(project, "Routed", source, "generic"))
            {
                new ProjectSettings(store).TargetLanguageSlot = "fr";
                var service = new ProjectService(store);
                service.Scan();
                var unit = Assert.Single(store.Units());
                unit.Target = "ابدأ";
                store.Save(unit, approve: true);
                store.LastOutput = service.Build(ws.PathOf("routed-out"), final: true).Directory;
            }

            var report = ProjectEvidence.Capture(project);
            Assert.True(report.CanObserve);
            Assert.Equal(OutputCheck.Review, report.Output!.ApprovedIds);
            Assert.Equal(OutputCheck.Passed, report.Output.ReadBack);
            Assert.Equal(OutputCheck.Untested, report.Output.Encoding);
            Assert.Equal(OutputCheck.Untested, report.Output.Runtime);

            string enReport = report.Render(false, AppearanceObservation.LooksCorrect);
            Assert.Contains("Automatic runtime test unperformed", enReport);
            Assert.Contains("User observation for this package · looks correct", enReport);
            Assert.Contains("ID match · review", enReport);
            Assert.Contains("Installation · untested", enReport);
            Assert.Contains("Rollback · untested", enReport);
            Assert.Contains("Restoration · untested", enReport);

            string arReport = report.Render(true, AppearanceObservation.IssuesObserved);
            Assert.Contains("لم يُختبر تلقائيًا", arReport);
            Assert.Contains("ملاحظة المستخدم لهذه الحزمة · توجد مشكلات", arReport);
        }

        // 2. Transformed build (Unreal ModeAll)
        using (var ws = new TempWorkspace())
        {
            string paks = Directory.CreateDirectory(ws.PathOf("ue-app", "Demo", "Content", "Paks")).FullName;
            string pak = Path.Combine(paks, "Demo-Windows.pak");
            byte[] locres = UnrealLocresFormat.Write(new UnrealLocresFormat.LocresDocument(3, [
                new UnrealLocresFormat.LocresNamespace(10u, "UI", [new UnrealLocresFormat.LocresEntry(100u, "Start", 101u, "Play now")])
            ]));
            UnrealPakCodec.WritePatchPak(pak, "../../../", [
                new UnrealPakPatchFile("Demo/Content/Localization/Game/en/Game.locres", locres)
            ], targetVersion: 11);

            string project = ws.PathOf("ue-proj");
            using (var store = ProjectStore.Create(project, "UE", ws.PathOf("ue-app")))
            {
                var service = new ProjectService(store);
                service.Scan();
                new ProjectSettings(store).SaveUnrealDisplayOptions(new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeAll));
                var unit = Assert.Single(store.Units());
                unit.Target = "ابدأ اللعب";
                store.Save(unit, approve: true);
                store.LastOutput = service.Build(ws.PathOf("ue-out"), final: true).Directory;
            }

            var report = ProjectEvidence.Capture(project);
            Assert.True(report.CanObserve);
            Assert.Equal(OutputCheck.Review, report.Output!.ApprovedIds);
            Assert.Equal(OutputCheck.Passed, report.Output.ReadBack);
            Assert.Equal(OutputCheck.Untested, report.Output.Runtime);
            string enReport = report.Render(false, AppearanceObservation.LooksCorrect);
            Assert.Contains("User observation for this package · looks correct", enReport);
            Assert.Contains("ID match · review", enReport);
            Assert.Contains("Installation · untested", enReport);
        }

        // 3. Binary build (GameMaker data.win with GameMakerShapeArabic)
        using (var ws = new TempWorkspace())
        {
            string dataWin = ws.PathOf("gm-app", "data.win");
            Directory.CreateDirectory(Path.GetDirectoryName(dataWin)!);
            File.WriteAllBytes(dataWin, BuildMinimalDataWin());

            string project = ws.PathOf("gm-proj");
            using (var store = ProjectStore.Create(project, "GM", dataWin))
            {
                new ProjectSettings(store).GameMakerShapeArabic = true;
                var service = new ProjectService(store);
                service.Scan();
                var start = store.Units("Start Game").Single();
                start.Target = "ابدأ اللعبة";
                store.Save(start, approve: true);
                store.LastOutput = service.Build(ws.PathOf("gm-out"), final: true).Directory;
            }

            var report = ProjectEvidence.Capture(project);
            Assert.True(report.CanObserve);
            Assert.Equal(OutputCheck.Review, report.Output!.ApprovedIds);
            Assert.Equal(OutputCheck.Passed, report.Output.ReadBack);
            Assert.Equal(OutputCheck.Untested, report.Output.Encoding);
            Assert.Equal(OutputCheck.Untested, report.Output.Runtime);
            string enReport = report.Render(false, AppearanceObservation.LooksCorrect);
            Assert.Contains("User observation for this package · looks correct", enReport);
            Assert.Contains("ID match · review", enReport);
            Assert.Contains("Installation · untested", enReport);
        }
    }

    [Fact]
    public void RejectsObservationOnFailedChecksTamperedPayloadOrMissingManifest()
    {
        using var ws = new TempWorkspace();
        string source = Directory.CreateDirectory(ws.PathOf("app")).FullName;
        File.WriteAllText(Path.Combine(source, "ui.json"), """{"back":"Go back","next":"Next page"}""");
        string project = ws.PathOf("proj");
        string outDir;
        using (var store = ProjectStore.Create(project, "App", source, "generic"))
        {
            var service = new ProjectService(store);
            service.Scan();
            foreach (var u in store.Units())
            {
                u.Target = u.Source == "Go back" ? "عودة" : "التالي";
                store.Save(u, approve: true);
            }
            outDir = service.Build(ws.PathOf("out"), final: true).Directory;
            store.LastOutput = outDir;
        }

        string uiOut = Path.Combine(outDir, "resources", "ui.json");
        byte[] validUi = File.ReadAllBytes(uiOut);
        string manifestPath = Path.Combine(outDir, "manifest.json");
        string validManifest = File.ReadAllText(manifestPath);
        string installPath = Path.Combine(outDir, "install.json");
        string validInstall = File.ReadAllText(installPath);

        // Tampered payload without updating manifest hash -> ReadBack == Failed -> CanObserve == false
        File.WriteAllText(uiOut, """{"back":"مختلف","next":"التالي"}""");
        var tampered = ProjectEvidence.Capture(project);
        Assert.Equal(OutputCheck.Failed, tampered.Output!.ReadBack);
        Assert.False(tampered.CanObserve);
        Assert.DoesNotContain("looks correct", tampered.Render(false, AppearanceObservation.LooksCorrect));
        Assert.Contains("Manual appearance · untested", tampered.Render(false, AppearanceObservation.LooksCorrect));

        // Swapped locators with matching manifest hash -> ApprovedIds == Failed -> CanObserve == false
        File.WriteAllText(uiOut, """{"next":"عودة","back":"التالي"}""");
        UpdateOutputFileHash(ws, outDir, File.ReadAllBytes(uiOut));
        var wrongIds = ProjectEvidence.Capture(project);
        Assert.Equal(OutputCheck.Passed, wrongIds.Output!.ReadBack);
        Assert.Equal(OutputCheck.Failed, wrongIds.Output.ApprovedIds);
        Assert.False(wrongIds.CanObserve);
        Assert.DoesNotContain("looks correct", wrongIds.Render(false, AppearanceObservation.LooksCorrect));

        // Bad UTF-8 encoding with matching manifest hash -> Encoding == Failed -> CanObserve == false
        File.WriteAllBytes(uiOut, [0xff]);
        UpdateOutputFileHash(ws, outDir, [0xff]);
        var badEncoding = ProjectEvidence.Capture(project);
        Assert.Equal(OutputCheck.Passed, badEncoding.Output!.ReadBack);
        Assert.Equal(OutputCheck.Failed, badEncoding.Output.Encoding);
        Assert.False(badEncoding.CanObserve);
        Assert.DoesNotContain("looks correct", badEncoding.Render(false, AppearanceObservation.LooksCorrect));

        // Restore valid output, then test missing/malformed manifest
        File.WriteAllBytes(uiOut, validUi);
        File.WriteAllText(manifestPath, validManifest);
        File.WriteAllText(installPath, validInstall);
        Assert.True(ProjectEvidence.Capture(project).CanObserve);

        File.Delete(manifestPath);
        var missingManifest = ProjectEvidence.Capture(project);
        Assert.Equal(OutputCheck.Failed, missingManifest.Output!.Build);
        Assert.False(missingManifest.CanObserve);
        Assert.DoesNotContain("looks correct", missingManifest.Render(false, AppearanceObservation.LooksCorrect));

        File.WriteAllText(manifestPath, "{");
        var brokenManifest = ProjectEvidence.Capture(project);
        Assert.Equal(OutputCheck.Failed, brokenManifest.Output!.Build);
        Assert.False(brokenManifest.CanObserve);
        Assert.DoesNotContain("looks correct", brokenManifest.Render(false, AppearanceObservation.LooksCorrect));
    }

    [Fact]
    public void RecaptureAndRebuildDoNotCarryOverObservationState()
    {
        using var ws = new TempWorkspace();
        string source = Directory.CreateDirectory(ws.PathOf("app")).FullName;
        File.WriteAllText(Path.Combine(source, "ui.json"), """{"start":"Play"}""");
        string project = ws.PathOf("proj");
        string out1;
        using (var store = ProjectStore.Create(project, "App", source, "generic"))
        {
            var service = new ProjectService(store);
            service.Scan();
            var u = Assert.Single(store.Units());
            u.Target = "ابدأ";
            store.Save(u, approve: true);
            out1 = service.Build(ws.PathOf("out-1"), final: true).Directory;
            store.LastOutput = out1;
        }

        var first = ProjectEvidence.Capture(project);
        Assert.True(first.CanObserve);
        Assert.Contains("User observation for this package · looks correct",
            first.Render(false, AppearanceObservation.LooksCorrect));

        using (var store = new ProjectStore(project))
        {
            var u = Assert.Single(store.Units());
            u.Target = "ابدأ الآن";
            store.Save(u, approve: true);
            store.LastOutput = new ProjectService(store).Build(ws.PathOf("out-2"), final: true).Directory;
        }

        var second = ProjectEvidence.Capture(project);
        Assert.True(second.CanObserve);
        Assert.NotEqual(first.Output!.ManifestSha256, second.Output!.ManifestSha256);
        string defaultRender = second.Render(false);
        Assert.Contains("Manual appearance · untested", defaultRender);
        Assert.DoesNotContain("User observation", defaultRender);
        Assert.DoesNotContain("looks correct", defaultRender);
    }

    [Fact]
    public void WriteReportFileCreatesUtf8AndRefusesOverwrite()
    {
        using var ws = new TempWorkspace();
        string created = ws.PathOf("evidence-report.txt");
        const string content = "تقرير الأدلة · Locara evidence\nLine 2";
        ProjectEvidence.WriteReportFile(created, content);
        byte[] bytes = File.ReadAllBytes(created);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal(content, System.Text.Encoding.UTF8.GetString(bytes));

        string existing = ws.PathOf("sentinel.txt");
        byte[] sentinel = "KEEP-ME-UNTOUCHED\n"u8.ToArray();
        File.WriteAllBytes(existing, sentinel);
        Assert.Throws<IOException>(() => ProjectEvidence.WriteReportFile(existing, "OVERWRITTEN"));
        Assert.Equal(sentinel, File.ReadAllBytes(existing));
    }

    private static void UpdateOutputFileHash(TempWorkspace _, string outDir, byte[] payloadBytes)
    {
        string hash = Identity.Hash(payloadBytes);
        string manifestPath = Path.Combine(outDir, "manifest.json");
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifestPath))!;
        manifest["files"]![0]!["hash"] = hash;
        string installPath = Path.Combine(outDir, "install.json");
        var install = System.Text.Json.JsonSerializer.Deserialize<InstallManifest>(File.ReadAllText(installPath))!;
        File.WriteAllText(installPath, System.Text.Json.JsonSerializer.Serialize(
            install with { Changes = [install.Changes.Single() with { LocalizedHash = hash }] }));
        manifest["verification"]!["Install"] = Identity.Hash(File.ReadAllBytes(installPath));
        File.WriteAllText(manifestPath, manifest.ToJsonString());
    }

    private static byte[] BuildMinimalDataWin()
    {
        string[] strings = ["chronicles", "Default", "ChroniclesGame", "Chronicles of Dawn", "Start Game", "Inventory Full"];
        const int Gen8Size = 108;
        int strgHeader = 8 + 8 + Gen8Size;
        int tableStart = strgHeader + 8 + 4;
        int cursor = tableStart + strings.Length * 4;
        var offsets = new uint[strings.Length];
        var entries = new List<byte[]>();
        for (int i = 0; i < strings.Length; i++)
        {
            offsets[i] = (uint)cursor;
            byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(strings[i]);
            using var entry = new MemoryStream();
            entry.Write(BitConverter.GetBytes((uint)utf8.Length));
            entry.Write(utf8);
            entry.WriteByte(0);
            while (entry.Length % 4 != 0) entry.WriteByte(0);
            entries.Add(entry.ToArray());
            cursor += (int)entry.Length;
        }

        using var ms = new MemoryStream();
        ms.Write("FORM"u8);
        ms.Write(new byte[4]);
        ms.Write("GEN8"u8);
        ms.Write(BitConverter.GetBytes((uint)Gen8Size));
        byte[] gen8 = new byte[Gen8Size];
        gen8[1] = 17;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(gen8.AsSpan(4), offsets[0] + 4);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(gen8.AsSpan(8), offsets[1] + 4);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(gen8.AsSpan(40), offsets[2] + 4);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(gen8.AsSpan(60), 1280);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(gen8.AsSpan(64), 720);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(gen8.AsSpan(100), offsets[3] + 4);
        ms.Write(gen8);
        ms.Write("STRG"u8);
        ms.Write(BitConverter.GetBytes((uint)(cursor - (strgHeader + 8))));
        ms.Write(BitConverter.GetBytes((uint)strings.Length));
        foreach (uint offset in offsets) ms.Write(BitConverter.GetBytes(offset));
        foreach (byte[] entry in entries) ms.Write(entry);
        byte[] bytes = ms.ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
        return bytes;
    }
}

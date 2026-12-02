using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

/// <summary>
/// Wave 3-C regressions: SQLite lock-hold reduction in Scan and Build, streaming deferred
/// untranslated language-slot fallbacks, and targeted json_each unit loading on Team Resume.
/// </summary>
public sealed class TransactionAndStreamingScaleTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void ScanClassificationOutsideWriteLockPreservesVerdictsAdvisoriesAndHumanOnlyMode()
    {
        using var ws = new TempWorkspace();
        string gameDir = Directory.CreateDirectory(ws.PathOf("scan-game")).FullName;
        string enPath = Path.Combine(gameDir, "locales", "en-US", "dialogue.json");
        string frPath = Path.Combine(gameDir, "locales", "fr-FR", "dialogue.json");
        string auxPath = Path.Combine(gameDir, "data", "config.json");
        string mixedPath = Path.Combine(gameDir, "locales", "en-US", "mixed.json");

        Directory.CreateDirectory(Path.GetDirectoryName(enPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(frPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(auxPath)!);

        var enLines = Enumerable.Range(1, 25)
            .ToDictionary(i => $"line_{i:00}", i => $"Welcome traveler number {i}, please follow the lantern path.");
        var frLines = Enumerable.Range(1, 25)
            .ToDictionary(i => $"line_{i:00}", i => $"Bienvenue voyageur numero {i}, suivez le chemin de la lanterne.");
        var auxData = new Dictionary<string, string>
        {
            ["asset_id"] = "prefab_ui_root_v2",
            ["shader_path"] = "Assets/Shaders/StandardLit.shader",
            ["scene_guid"] = "a1b2c3d4e5f60718293a4b5c6d7e8f90"
        };
        var mixedData = new Dictionary<string, string>
        {
            ["quest_title"] = "The Lantern Across the Valley",
            ["quest_desc"] = "Speak with the keeper before sunset arrives.",
            ["prefab_ref"] = "Assets/Prefabs/LanternKeeper.prefab",
            ["internal_id"] = "quest_lantern_001_v2",
            ["shader_key"] = "UI/DefaultFont_SDF",
            ["event_tag"] = "EVT_LANTERN_INIT_01",
            ["script_path"] = "scripts/quests/lantern_init.lua"
        };

        File.WriteAllText(enPath, JsonSerializer.Serialize(enLines), new UTF8Encoding(false));
        File.WriteAllText(frPath, JsonSerializer.Serialize(frLines), new UTF8Encoding(false));
        File.WriteAllText(auxPath, JsonSerializer.Serialize(auxData), new UTF8Encoding(false));
        File.WriteAllText(mixedPath, JsonSerializer.Serialize(mixedData), new UTF8Encoding(false));

        using var store = ProjectStore.Create(ws.PathOf("scan-proj"), "ScanScale", gameDir);
        var service = new ProjectService(store);
        var scan = service.Scan();

        Assert.Equal(4, scan.Files);
        Assert.Equal(25, scan.Units);
        Assert.Contains(scan.Diagnostics, d => d.Path.Contains("fr-FR", StringComparison.OrdinalIgnoreCase));

        var files = service.ScannedFiles().ToDictionary(f => f.Path, StringComparer.Ordinal);
        Assert.Equal(FileQualityVerdict.Translatable, files["locales/en-US/dialogue.json"].Verdict);
        Assert.True(files["locales/en-US/dialogue.json"].Included);
        Assert.Equal(FileQualityVerdict.SecondaryLanguage, files["locales/fr-FR/dialogue.json"].Verdict);
        Assert.False(files["locales/fr-FR/dialogue.json"].Included);
        Assert.Equal(FileQualityVerdict.AuxiliaryData, files["data/config.json"].Verdict);
        Assert.False(files["data/config.json"].Included);
        Assert.Equal(FileQualityVerdict.Mixed, files["locales/en-US/mixed.json"].Verdict);
        Assert.False(files["locales/en-US/mixed.json"].Included);

        // Enable the mixed file in human-only mode, modify it to force re-extraction + rescan,
        // and confirm precomputed humanOnly technical filtering still excludes technical entries.
        service.SetFileIncluded("locales/en-US/mixed.json", included: true, humanOnly: true);
        mixedData["quest_hint"] = "Follow the blue flames along the northern ridge.";
        File.WriteAllText(mixedPath, JsonSerializer.Serialize(mixedData), new UTF8Encoding(false));

        var rescan = service.Scan();
        Assert.Equal(4, rescan.Files);
        var activeMixed = store.Units(limit: -1)
            .Where(u => u.Path == "locales/en-US/mixed.json")
            .Select(u => u.Source)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("The Lantern Across the Valley", activeMixed);
        Assert.Contains("Follow the blue flames along the northern ridge.", activeMixed);
        Assert.DoesNotContain("Assets/Prefabs/LanternKeeper.prefab", activeMixed);
        Assert.DoesNotContain("scripts/quests/lantern_init.lua", activeMixed);
    }

    [Fact]
    public async Task ScanRejectsConcurrentScanVersionChangeInsideImmediateTransaction()
    {
        using var ws = new TempWorkspace();
        string gameDir = Directory.CreateDirectory(ws.PathOf("scan-conflict-game")).FullName;
        for (int i = 0; i < 8; i++)
        {
            var data = Enumerable.Range(0, 15)
                .ToDictionary(j => $"k_{j}", j => $"Dialog line {j} from file {i} with enough human text.");
            File.WriteAllText(
                Path.Combine(gameDir, $"dialog_{i:00}.json"),
                JsonSerializer.Serialize(data),
                new UTF8Encoding(false));
        }

        string projectDir = ws.PathOf("scan-conflict-proj");
        using var store = ProjectStore.Create(projectDir, "ScanConflict", gameDir);
        var service = new ProjectService(store);
        Assert.Equal(8, service.Scan().Files);

        // Modify a file so the second scan must re-extract, classify, and enter BEGIN IMMEDIATE.
        File.WriteAllText(
            Path.Combine(gameDir, "dialog_00.json"),
            """{"k_0":"Updated dialog line after concurrent edit."}""",
            new UTF8Encoding(false));

        using var writer = new ProjectStore(projectDir, commandTimeout: 10);
        writer.Execute("BEGIN IMMEDIATE");
        string bumpedVersion = "concurrent-" + Guid.NewGuid().ToString("N");
        writer.Set("scan_version", bumpedVersion);

        using var started = new ManualResetEventSlim(false);
        var scanTask = Task.Run(() =>
        {
            started.Set();
            return service.Scan();
        });

        try
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
            // Let Scan read the committed (older) scan_version, extract & classify files outside
            // the writer lock, and block waiting for BEGIN IMMEDIATE while writer still holds it.
            await Task.Delay(350);
            Assert.False(scanTask.IsCompleted);
            writer.Execute("COMMIT");
        }
        catch
        {
            try { writer.Execute("ROLLBACK"); } catch { }
            throw;
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => scanTask);
        Assert.Contains("Project settings changed", error.Message, StringComparison.Ordinal);
        Assert.Equal(bumpedVersion, new ProjectSettings(store).ScanVersion);
        Assert.Equal(120, store.Units(limit: -1).Count);
    }

    [Fact]
    public async Task BuildReleasesSqliteReadTransactionBeforeHeavyStagingAndAllowsConcurrentWritesAndCheckpoint()
    {
        using var ws = new TempWorkspace();
        string gameDir = Directory.CreateDirectory(ws.PathOf("build-lock-game")).FullName;
        string locPath = Path.Combine(gameDir, "strings.json");
        File.WriteAllText(locPath, """{"title":"Welcome Home","start":"Start Journey"}""", new UTF8Encoding(false));

        // Add several multi-megabyte opaque asset files so Build spends real disk I/O time
        // in WriteIndexed and readBack verification.
        byte[] payload = new byte[2 * 1024 * 1024];
        new Random(42).NextBytes(payload);
        for (int i = 0; i < 6; i++)
            File.WriteAllBytes(Path.Combine(gameDir, $"asset_{i:00}.bin"), payload);

        string projectDir = ws.PathOf("build-lock-proj");
        using var store = ProjectStore.Create(projectDir, "BuildLock", gameDir);
        var service = new ProjectService(store);
        Assert.Equal(2, service.Scan().Units);

        var units = store.Units(limit: -1);
        foreach (var unit in units)
            unit.Target = unit.Source == "Welcome Home" ? "أهلاً بعودتك" : "ابدأ الرحلة";
        store.SavePage(units.Select(u => (u, Approve: true)).ToList());

        var plan = service.Preview(final: true);
        string buildOut = ws.PathOf("build-lock-out");

        using var concurrentStore = new ProjectStore(projectDir, commandTimeout: 2);
        int concurrentWrites = 0;
        int checkpointCompleted = 0;

        var buildTask = Task.Run(() => service.Build(buildOut, final: true, reviewed: plan, overlayOnly: false));
        while (!buildTask.IsCompleted)
        {
            concurrentStore.Set("concurrent_probe", $"tick-{++concurrentWrites}");
            var checkpoint = concurrentStore.Query(
                "PRAGMA wal_checkpoint(TRUNCATE)",
                r => (Busy: r.GetInt32(0), Log: r.GetInt32(1), Checkpointed: r.GetInt32(2))).Single();
            if (checkpoint.Busy == 0)
                checkpointCompleted++;
            await Task.Delay(5);
        }

        var result = await buildTask;
        Assert.Equal(2, result.Translations);
        Assert.True(concurrentWrites > 0, "Expected concurrent writes to succeed while Build staged output.");
        Assert.True(checkpointCompleted > 0, "Expected WAL TRUNCATE checkpoint to succeed during Build without an open read lock.");

        // Confirm no open transaction leaked after Build completes.
        var postCheckpoint = concurrentStore.Query(
            "PRAGMA wal_checkpoint(TRUNCATE)",
            r => r.GetInt32(0)).Single();
        Assert.Equal(0, postCheckpoint);
        Assert.Equal($"tick-{concurrentWrites}", store.Get("concurrent_probe"));

        string builtJson = File.ReadAllText(Path.Combine(result.Directory, "resources", "strings.json"), Encoding.UTF8);
        Assert.Contains("أهلاً بعودتك", builtJson, StringComparison.Ordinal);
        Assert.Contains("ابدأ الرحلة", builtJson, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildStreamsDeferredUntranslatedLanguageSlotFallbacksByteIdentically(bool useArchive)
    {
        using var ws = new TempWorkspace();
        string enDialogue = """{"hero":"The storm is clearing.","guide":"Let us move at dawn."}""";
        string deDialogue = """{"hero":"Der Sturm zieht ab.","guide":"Gehen wir im Morgengrauen."}""";

        // Large untranslated English codex file (>200 KB) to exercise streamed fallback staging.
        var largeCodexEn = Enumerable.Range(1, 2500)
            .ToDictionary(i => $"entry_{i:0000}", i => $"Chronicle entry {i:0000}: The ancient lighthouse guarded the eastern strait.");
        var largeCodexDe = Enumerable.Range(1, 2500)
            .ToDictionary(i => $"entry_{i:0000}", i => $"Chronikeintrag {i:0000}: Der alte Leuchtturm bewachte die oestliche Meerenge.");
        byte[] enCodexBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(largeCodexEn));
        byte[] deCodexBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(largeCodexDe));
        byte[] enDialogueBytes = Encoding.UTF8.GetBytes(enDialogue);
        byte[] deDialogueBytes = Encoding.UTF8.GetBytes(deDialogue);

        string sourcePath;
        if (!useArchive)
        {
            string gameDir = Directory.CreateDirectory(ws.PathOf("slot-stream-folder")).FullName;
            Directory.CreateDirectory(Path.Combine(gameDir, "locales", "en-US"));
            Directory.CreateDirectory(Path.Combine(gameDir, "locales", "de-DE"));
            File.WriteAllBytes(Path.Combine(gameDir, "locales", "en-US", "dialogue.json"), enDialogueBytes);
            File.WriteAllBytes(Path.Combine(gameDir, "locales", "en-US", "codex.json"), enCodexBytes);
            File.WriteAllBytes(Path.Combine(gameDir, "locales", "de-DE", "dialogue.json"), deDialogueBytes);
            File.WriteAllBytes(Path.Combine(gameDir, "locales", "de-DE", "codex.json"), deCodexBytes);
            sourcePath = gameDir;
        }
        else
        {
            sourcePath = ws.PathOf("slot-stream-archive.zip");
            using var zip = ZipFile.Open(sourcePath, ZipArchiveMode.Create);
            // Put de-DE before en-US to verify order-independent ZIP streaming fallback.
            WriteZipBytes(zip, "locales/de-DE/codex.json", deCodexBytes);
            WriteZipBytes(zip, "locales/de-DE/dialogue.json", deDialogueBytes);
            WriteZipBytes(zip, "locales/en-US/codex.json", enCodexBytes);
            WriteZipBytes(zip, "locales/en-US/dialogue.json", enDialogueBytes);
        }

        using var store = ProjectStore.Create(ws.PathOf("slot-stream-proj"), "SlotStream", sourcePath);
        var service = new ProjectService(store);
        var scan = service.Scan();
        Assert.Equal(2502, scan.Units);

        // Translate and approve ONLY dialogue.json, leaving codex.json completely untranslated.
        var dialogueUnits = store.Units(limit: -1)
            .Where(u => u.Path.EndsWith("dialogue.json", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Equal(2, dialogueUnits.Count);
        foreach (var unit in dialogueUnits)
            unit.Target = unit.Source.Contains("storm", StringComparison.OrdinalIgnoreCase) ? "العاصفة تنقشع." : "لننطلق عند الفجر.";
        store.SavePage(dialogueUnits.Select(u => (u, Approve: true)).ToList());

        new ProjectSettings(store).TargetLanguageSlot = "de-DE";
        var preview = service.Preview(final: true);
        Assert.Equal(2, preview.Resources.Sum(r => r.Translations));
        Assert.DoesNotContain(preview.ChangedFiles, p => p.Contains("en-US", StringComparison.OrdinalIgnoreCase));

        string outDir = ws.PathOf("slot-stream-out");
        var built = service.Build(outDir, final: true, reviewed: preview);
        Assert.Equal(2, built.Translations);
        Assert.False(Directory.Exists(Path.Combine(built.Directory, "rewrites")));

        if (!useArchive)
        {
            string outDeDialogue = File.ReadAllText(Path.Combine(built.Directory, "resources", "locales", "de-DE", "dialogue.json"), Encoding.UTF8);
            byte[] outDeCodex = File.ReadAllBytes(Path.Combine(built.Directory, "resources", "locales", "de-DE", "codex.json"));
            Assert.Contains("العاصفة تنقشع.", outDeDialogue, StringComparison.Ordinal);
            Assert.Contains("لننطلق عند الفجر.", outDeDialogue, StringComparison.Ordinal);
            Assert.Equal(enCodexBytes, outDeCodex);
            Assert.Equal(enDialogueBytes, File.ReadAllBytes(Path.Combine(sourcePath, "locales", "en-US", "dialogue.json")));
            Assert.Equal(enCodexBytes, File.ReadAllBytes(Path.Combine(sourcePath, "locales", "en-US", "codex.json")));
        }
        else
        {
            string builtZipPath = Path.Combine(built.Directory, Path.GetFileName(sourcePath));
            using var builtZip = ZipFile.OpenRead(builtZipPath);
            Assert.Equal(enDialogueBytes, ReadZipBytes(builtZip, "locales/en-US/dialogue.json"));
            Assert.Equal(enCodexBytes, ReadZipBytes(builtZip, "locales/en-US/codex.json"));
            Assert.Equal(enCodexBytes, ReadZipBytes(builtZip, "locales/de-DE/codex.json"));
            string builtDeDialogue = Encoding.UTF8.GetString(ReadZipBytes(builtZip, "locales/de-DE/dialogue.json"));
            Assert.Contains("العاصفة تنقشع.", builtDeDialogue, StringComparison.Ordinal);
            Assert.Contains("لننطلق عند الفجر.", builtDeDialogue, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TeamResumeOn2000UnitProjectLoadsOnlyPlanRowsAndPreservesNewerManualEdits()
    {
        using var ws = new TempWorkspace();
        string source = ws.PathOf("large-2000.json");
        var entries = Enumerable.Range(0, 2000)
            .ToDictionary(i => $"line_{i:0000}", i => $"Speak clearly, traveler number {i:0000}, and guard the gate.");
        File.WriteAllText(source, JsonSerializer.Serialize(entries), new UTF8Encoding(false));

        using var store = ProjectStore.Create(ws.PathOf("team-2000-proj"), "TeamScale", source);
        Assert.Equal(2000, new ProjectService(store).Scan().Units);

        var allUnits = store.Units(limit: -1);
        Assert.Equal(2000, allUnits.Count);

        var selected10 = allUnits.Take(10).ToList();
        var outsideUnit = allUnits[1500];
        outsideUnit.Target = "تعديل يدوي خارج خطة الفريق";
        store.Save(outsideUnit, approve: false);

        var team = new TranslationTeam(store);
        var step1Options = TestHelpers.ScopedOptions with { MaxRequests = 1 };
        var plan = team.Capture(selected10, step1Options, new(BatchSize: 5, Workers: 1, FastMode: false));
        Assert.Equal(2, plan.Batches.Length);

        // Step 1: Translate batch 0 only (stops at MaxRequests=1 before review/apply), leaving
        // persisted drafts + DraftRevision on batch 0 and batch 1 still in translate stage.
        var partial = await team.Run(plan, step1Options, null, send: (request, _) =>
        {
            Assert.Equal("translator", request.Role);
            return Task.FromResult(BuildTranslatorResponse(request.Data));
        });
        Assert.Equal(0, partial.Completed);
        Assert.Equal(1, partial.Usage.Requests);

        // Manually edit row 0 (which already has a persisted draft in batch 0) before resuming.
        var manuallyEdited = store.FindUnit(selected10[0].Id);
        const string manualTarget = "ترجمة يدوية أحدث أثناء الإيقاف";
        manuallyEdited.Target = manualTarget;
        store.Save(manuallyEdited, approve: false);

        // Step 2: Resume with targeted json_each row loading (only 10 IDs queried, not 2,000).
        var resumeOptions = TestHelpers.ScopedOptions with { MaxRequests = 20 };
        var resumed = await team.Run(team.Latest!, resumeOptions, null, send: (request, _) =>
        {
            if (request.Role == "translator")
                return Task.FromResult(BuildTranslatorResponse(request.Data));
            if (request.Role == "reviewer")
                return Task.FromResult(BuildReviewerOkResponse(request.Data));
            throw new InvalidOperationException("Unexpected role: " + request.Role);
        });

        Assert.Equal(2, resumed.Completed);
        Assert.Equal(9, resumed.Saved);

        // H1 manual edit on row 0 MUST be preserved with conflict note.
        var afterManual = store.FindUnit(selected10[0].Id);
        Assert.Equal(manualTarget, afterManual.Target);
        Assert.Equal(manuallyEdited.Revision, afterManual.Revision);
        Assert.Contains(team.Notes(plan), n => n.Id == selected10[0].Id && n.Issue == "تغيّر السطر أثناء عمل الفريق.");

        // Other 9 rows in the 10-row plan MUST be translated and saved.
        for (int i = 1; i < selected10.Count; i++)
        {
            var saved = store.FindUnit(selected10[i].Id);
            Assert.StartsWith("ترجمة:", saved.Target, StringComparison.Ordinal);
            Assert.Equal("translated", saved.Status);
        }

        // Unrelated 1,990 units outside the plan MUST remain untouched.
        var afterOutside = store.FindUnit(outsideUnit.Id);
        Assert.Equal("تعديل يدوي خارج خطة الفريق", afterOutside.Target);
        var counts = store.ReviewCounts();
        Assert.Equal(2000, counts["total"]);
        Assert.Equal(1989, counts["pending"]);
        Assert.Equal(11, counts["review"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TeamResumeReviewDraftsLoadsTargetedCandidatesWithIncludeApprovedSetting(bool includeApproved)
    {
        using var ws = new TempWorkspace();
        string source = ws.PathOf("review-resume.json");
        File.WriteAllText(source, """{"a":"Open the northern gate.","b":"Close the southern gate."}""", new UTF8Encoding(false));

        using var store = ProjectStore.Create(ws.PathOf("review-resume-proj"), "ReviewResume", source);
        Assert.Equal(2, new ProjectService(store).Scan().Units);
        var units = store.Units(limit: -1);
        units[0].Target = "افتح البوابة الشمالية.";
        units[1].Target = "أغلق البوابة الجنوبية.";
        store.Save(units[0], approve: false);
        store.Save(units[1], approve: true);

        var team = new TranslationTeam(store);
        var options = TestHelpers.ScopedOptions with { MaxRequests = 10 };
        var scopeUnits = includeApproved ? units : [units[0]];
        var plan = team.Capture(scopeUnits, options, new(ReviewDrafts: true, IncludeApproved: includeApproved, BatchSize: 5));

        // Seed the run as an existing paused review run (no drafts applied yet) to exercise PrepareRun resume path.
        var batch = Assert.Single(plan.Batches);
        string drafts = JsonSerializer.Serialize(batch.Rows.ToDictionary(r => r.Id, r => r.ExistingTarget), Json);
        store.Execute("""
            INSERT INTO team_runs(id,scope,package,engine,connection,settings_json,prompts_json,glossary_json,workers,active)
            VALUES($id,$scope,$pkg,$eng,$conn,$set,$pr,$gl,$w,1)
            """, ("$id", plan.Id), ("$scope", plan.Scope), ("$pkg", plan.Package), ("$eng", plan.Engine),
            ("$conn", plan.Connection), ("$set", JsonSerializer.Serialize(plan.Settings, Json)),
            ("$pr", JsonSerializer.Serialize(plan.Prompts, Json)), ("$gl", JsonSerializer.Serialize(plan.Glossary, Json)),
            ("$w", plan.Workers));
        store.Execute("""
            INSERT INTO team_batches(run_id,batch_id,section,rows_json,stage,drafts_json)
            VALUES($id,$bid,$sec,$rows,'review',$dr)
            """, ("$id", plan.Id), ("$bid", batch.Id), ("$sec", batch.Section),
            ("$rows", JsonSerializer.Serialize(batch.Rows, Json)), ("$dr", drafts));

        var result = await team.Run(team.Latest!, options, null, send: (request, _) =>
        {
            Assert.Equal("reviewer", request.Role);
            return Task.FromResult(BuildReviewerOkResponse(request.Data));
        });

        Assert.Equal(1, result.Completed);
        Assert.Equal(scopeUnits.Count, result.Saved);
        Assert.Empty(team.Notes(plan));
    }

    private static string BuildTranslatorResponse(string requestData)
    {
        using var doc = JsonDocument.Parse(requestData);
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in doc.RootElement.GetProperty("entries").EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString()!;
            string src = entry.GetProperty("source").GetString()!;
            output[id] = "ترجمة: " + src;
        }
        return JsonSerializer.Serialize(output, Json);
    }

    private static string BuildReviewerOkResponse(string requestData)
    {
        using var doc = JsonDocument.Parse(requestData);
        var output = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var entry in doc.RootElement.GetProperty("entries").EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString()!;
            output[id] = new { ok = true };
        }
        return JsonSerializer.Serialize(output, Json);
    }

    private static void WriteZipBytes(ZipArchive zip, string entryPath, byte[] bytes)
    {
        var entry = zip.CreateEntry(entryPath, CompressionLevel.Fastest);
        using var stream = entry.Open();
        stream.Write(bytes);
    }

    private static byte[] ReadZipBytes(ZipArchive zip, string entryPath)
    {
        var entry = zip.GetEntry(entryPath) ?? throw new FileNotFoundException(entryPath);
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }
}

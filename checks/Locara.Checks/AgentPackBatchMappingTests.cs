using System.Text.Json;
using System.Text.Json.Nodes;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class AgentPackBatchMappingTests
{
    private static ProjectStore CreateScannedProject(
        TempWorkspace ws,
        Dictionary<string, string> entries,
        string name = "AgentPackTest",
        string engine = "generic")
    {
        string sourceDir = Directory.CreateDirectory(ws.PathOf($"{name}-game")).FullName;
        File.WriteAllText(Path.Combine(sourceDir, "strings.json"), JsonSerializer.Serialize(entries));
        string projDir = ws.PathOf($"{name}-proj");
        var store = ProjectStore.Create(projDir, name, sourceDir, engine);
        new ProjectService(store).Scan();
        return store;
    }

    private static List<(string Id, string Text)> ReadBatchEntries(string batchFilePath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(batchFilePath));
        var list = new List<(string Id, string Text)>();
        foreach (var entry in doc.RootElement.GetProperty("entries").EnumerateArray())
        {
            list.Add((
                entry.GetProperty("id").GetString() ?? "",
                entry.GetProperty("text").GetString() ?? ""));
        }
        return list;
    }

    private static Dictionary<string, string> BuildValidBatchReply(string batchFilePath, string prefix)
    {
        var entries = ReadBatchEntries(batchFilePath);
        var reply = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < entries.Count; i++)
        {
            var (id, text) = entries[i];
            reply[id] = text.Contains("__LOCARA_0__", StringComparison.Ordinal)
                ? $"{prefix} {i + 1} __LOCARA_0__"
                : $"{prefix} {i + 1}";
        }
        return reply;
    }

    private static Dictionary<string, string> BuildTwoBatchEntries(int batch1Count, int batch2Count)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        int total = batch1Count + batch2Count;
        for (int i = 1; i <= total; i++)
        {
            // Place matching placeholder shapes at the same offsets in both batches
            bool isBatch1 = i <= batch1Count;
            int posInBatch = isBatch1 ? i : i - batch1Count;
            entries[$"k_{i:000}"] = posInBatch switch
            {
                1 => isBatch1 ? "Welcome {player} to North Harbor." : "Goodbye {player} from South Ridge.",
                2 => isBatch1 ? "Collect %d iron coins." : "Spend %d silver shards.",
                _ => isBatch1 ? $"North quest line {posInBatch}" : $"South quest line {posInBatch}"
            };
        }
        return entries;
    }

    [Fact]
    public void SwappedEqualStructureBatchRepliesAreRejectedWithZeroApplied()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, BuildTwoBatchEntries(20, 20));

        string packDir = ws.PathOf("swapped-equal");
        var export = ChatBridge.ExportAgentPack(store, packDir, batchSize: 20);
        Assert.Equal(2, export.BatchCount);

        var batch1Reply = BuildValidBatchReply(export.BatchFiles[0], "شمال");
        var batch2Reply = BuildValidBatchReply(export.BatchFiles[1], "جنوب");

        // Swap replies: batch 2 goes into batch-001.json and batch 1 goes into batch-002.json
        File.WriteAllText(
            Path.Combine(packDir, "translated", "batch-001.json"),
            JsonSerializer.Serialize(batch2Reply));
        File.WriteAllText(
            Path.Combine(packDir, "translated", "batch-002.json"),
            JsonSerializer.Serialize(batch1Reply));

        var preview = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(0, preview.ReadyCount);
        Assert.False(preview.CanApply);
        Assert.Equal(0, preview.TranslatedBatchesFound);
        Assert.Equal(2, preview.ParseErrors.Count);

        var applied = ChatBridge.ApplyAgentPack(store, preview, autoApprove: true);
        Assert.Equal(0, applied.AppliedCount);
        Assert.Equal(0, applied.ApprovedCount);
        Assert.Empty(applied.NewlyApprovedPairs);
        Assert.All(store.Units(limit: -1), u =>
        {
            Assert.Equal("pending", u.Status);
            Assert.Equal("", u.Target);
        });
    }

    [Fact]
    public void DuplicatedBatchReplyAcrossBatchesAcceptsOnlyMatchingBatch()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, BuildTwoBatchEntries(20, 20));

        string packDir = ws.PathOf("duplicated-reply");
        var export = ChatBridge.ExportAgentPack(store, packDir, batchSize: 20);
        Assert.Equal(2, export.BatchCount);

        string batch1Json = JsonSerializer.Serialize(BuildValidBatchReply(export.BatchFiles[0], "دفعة أولى"));
        File.WriteAllText(Path.Combine(packDir, "translated", "batch-001.json"), batch1Json);
        File.WriteAllText(Path.Combine(packDir, "translated", "batch-002.json"), batch1Json);

        var preview = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(1, preview.TranslatedBatchesFound);
        Assert.Equal(20, preview.ReadyCount);
        Assert.Single(preview.ParseErrors);

        var applied = ChatBridge.ApplyAgentPack(store, preview, autoApprove: false);
        Assert.Equal(20, applied.AppliedCount);

        var allUnits = store.Units(limit: -1);
        Assert.Equal(20, allUnits.Count(u => u.Status == "translated"));
        Assert.Equal(20, allUnits.Count(u => u.Status == "pending" && u.Target == ""));
        Assert.All(allUnits.Where(u => u.Source.Contains("South", StringComparison.Ordinal)), u =>
        {
            Assert.Equal("pending", u.Status);
            Assert.Equal("", u.Target);
        });
    }

    [Fact]
    public void UnequalSizeBatchSwapIsRejectedWithoutPartialAcceptanceOrSilentDrop()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, BuildTwoBatchEntries(20, 5));

        string packDir = ws.PathOf("unequal-swap");
        var export = ChatBridge.ExportAgentPack(store, packDir, batchSize: 20);
        Assert.Equal(2, export.BatchCount);

        var largeBatch1Reply = BuildValidBatchReply(export.BatchFiles[0], "كبير");
        var smallBatch2Reply = BuildValidBatchReply(export.BatchFiles[1], "صغير");

        // Drop 20-entry batch 1 reply into 5-entry batch-002.json and 5-entry batch 2 reply into 20-entry batch-001.json
        File.WriteAllText(
            Path.Combine(packDir, "translated", "batch-002.json"),
            JsonSerializer.Serialize(largeBatch1Reply));
        File.WriteAllText(
            Path.Combine(packDir, "translated", "batch-001.json"),
            JsonSerializer.Serialize(smallBatch2Reply));

        var preview = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(0, preview.ReadyCount);
        Assert.False(preview.CanApply);
        Assert.Equal(0, preview.TranslatedBatchesFound);
        Assert.Equal(2, preview.ParseErrors.Count);
        Assert.Equal(0, ChatBridge.ApplyAgentPack(store, preview).AppliedCount);
    }

    [Fact]
    public void CrossPackReplyTransplantInSameProjectIsRejected()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, BuildTwoBatchEntries(20, 5));

        string packADir = ws.PathOf("pack-a");
        string packBDir = ws.PathOf("pack-b");
        var exportA = ChatBridge.ExportAgentPack(store, packADir, batchSize: 20);
        var exportB = ChatBridge.ExportAgentPack(store, packBDir, batchSize: 20);

        var replyFromPackA = BuildValidBatchReply(exportA.BatchFiles[0], "حزمة قديمة");
        File.WriteAllText(
            Path.Combine(exportB.OutputDirectory, "translated", "batch-001.json"),
            JsonSerializer.Serialize(replyFromPackA));

        var previewB = ChatBridge.PreviewAgentPackImport(store, packBDir);
        Assert.Equal(0, previewB.ReadyCount);
        Assert.False(previewB.CanApply);
        Assert.Equal(0, previewB.TranslatedBatchesFound);
        Assert.Single(previewB.ParseErrors);
        Assert.Equal(0, ChatBridge.ApplyAgentPack(store, previewB).AppliedCount);
    }

    [Fact]
    public void ForeignProjectReplyTransplantIsRejected()
    {
        using var ws = new TempWorkspace();
        using var storeA = CreateScannedProject(ws, BuildTwoBatchEntries(20, 0), name: "ProjectA");
        using var storeB = CreateScannedProject(ws, BuildTwoBatchEntries(20, 0), name: "ProjectB");

        string packADir = ws.PathOf("proj-a-pack");
        string packBDir = ws.PathOf("proj-b-pack");
        ChatBridge.ExportAgentPack(storeA, packADir, batchSize: 20);
        var exportB = ChatBridge.ExportAgentPack(storeB, packBDir, batchSize: 20);

        var replyFromProjectB = BuildValidBatchReply(exportB.BatchFiles[0], "مشروع آخر");
        File.WriteAllText(
            Path.Combine(packADir, "translated", "batch-001.json"),
            JsonSerializer.Serialize(replyFromProjectB));

        var previewA = ChatBridge.PreviewAgentPackImport(storeA, packADir);
        Assert.Equal(0, previewA.ReadyCount);
        Assert.False(previewA.CanApply);
        Assert.Equal(0, previewA.TranslatedBatchesFound);
        Assert.Single(previewA.ParseErrors);
        Assert.Equal(0, ChatBridge.ApplyAgentPack(storeA, previewA).AppliedCount);
    }

    [Fact]
    public void ContaminatedKeysMismatchedEnvelopeRawEchoRejectedAndValidEnvelopeAccepted()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, BuildTwoBatchEntries(20, 5));

        string packDir = ws.PathOf("envelope-pack");
        var export = ChatBridge.ExportAgentPack(store, packDir, batchSize: 20);
        string reply1Path = Path.Combine(packDir, "translated", "batch-001.json");

        var b1Entries = ReadBatchEntries(export.BatchFiles[0]);
        var b2Entries = ReadBatchEntries(export.BatchFiles[1]);
        var validB1Reply = BuildValidBatchReply(export.BatchFiles[0], "صالح");

        using var b1Doc = JsonDocument.Parse(File.ReadAllText(export.BatchFiles[0]));
        string packId = b1Doc.RootElement.GetProperty("packId").GetString() ?? "";
        string batch1Fp = b1Doc.RootElement.GetProperty("batchFingerprint").GetString() ?? "";
        Assert.False(string.IsNullOrWhiteSpace(packId));
        Assert.False(string.IsNullOrWhiteSpace(batch1Fp));

        // 1. Contaminated reply: valid Batch 1 keys + 1 foreign key from Batch 2 -> reject entire batch
        var contaminated = new Dictionary<string, string>(validB1Reply, StringComparer.Ordinal)
        {
            [b2Entries[0].Id] = "عنصر دخيل من الدفعة الثانية"
        };
        File.WriteAllText(reply1Path, JsonSerializer.Serialize(contaminated));
        var previewContaminated = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(0, previewContaminated.ReadyCount);
        Assert.Equal(0, previewContaminated.TranslatedBatchesFound);
        Assert.Single(previewContaminated.ParseErrors);

        // 2. Wrapped envelope with wrong batch index
        File.WriteAllText(reply1Path, JsonSerializer.Serialize(new
        {
            packId,
            batch = 2,
            batchFingerprint = batch1Fp,
            translations = validB1Reply
        }));
        var previewWrongBatch = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(0, previewWrongBatch.ReadyCount);
        Assert.Equal(0, previewWrongBatch.TranslatedBatchesFound);
        Assert.Single(previewWrongBatch.ParseErrors);

        // 3. Wrapped envelope with wrong batchFingerprint
        File.WriteAllText(reply1Path, JsonSerializer.Serialize(new
        {
            packId,
            batch = 1,
            batchFingerprint = "deadbeef",
            translations = validB1Reply
        }));
        var previewWrongFp = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(0, previewWrongFp.ReadyCount);
        Assert.Equal(0, previewWrongFp.TranslatedBatchesFound);
        Assert.Single(previewWrongFp.ParseErrors);

        // 4. Wrapped envelope with wrong packId
        File.WriteAllText(reply1Path, JsonSerializer.Serialize(new
        {
            packId = "000000000000",
            batch = 1,
            batchFingerprint = batch1Fp,
            translations = validB1Reply
        }));
        var previewWrongPack = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(0, previewWrongPack.ReadyCount);
        Assert.Equal(0, previewWrongPack.TranslatedBatchesFound);
        Assert.Single(previewWrongPack.ParseErrors);

        // 5. Raw input echo: {"entries": [{"id":"...", "text":"..."}]} (no translation/target field)
        File.WriteAllText(reply1Path, JsonSerializer.Serialize(new
        {
            entries = b1Entries.Select(e => new { id = e.Id, text = e.Text }).ToArray()
        }));
        var previewRawEcho = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(0, previewRawEcho.ReadyCount);
        Assert.Equal(0, previewRawEcho.TranslatedBatchesFound);
        Assert.Single(previewRawEcho.ParseErrors);

        // 6. Direct copy of batches/batch-001.json into translated/batch-001.json
        File.Copy(export.BatchFiles[0], reply1Path, overwrite: true);
        var previewDirectCopy = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(0, previewDirectCopy.ReadyCount);
        Assert.Equal(0, previewDirectCopy.TranslatedBatchesFound);
        Assert.Single(previewDirectCopy.ParseErrors);

        // 6b. Duplicate key inside the same reply file -> rejected cleanly
        File.WriteAllText(reply1Path, $"{{\"{b1Entries[0].Id}\": \"أول\", \"{b1Entries[0].Id}\": \"ثان\"}}");
        var previewDuplicateKey = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(0, previewDuplicateKey.ReadyCount);
        Assert.Equal(0, previewDuplicateKey.TranslatedBatchesFound);
        Assert.Single(previewDuplicateKey.ParseErrors);

        // 7. Valid wrapped envelope with matching packId, batch, batchFingerprint -> accepted cleanly!
        File.WriteAllText(reply1Path, JsonSerializer.Serialize(new
        {
            packId,
            batch = 1,
            batchFingerprint = batch1Fp,
            translations = validB1Reply
        }));
        var previewValidEnvelope = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(20, previewValidEnvelope.ReadyCount);
        Assert.Equal(1, previewValidEnvelope.TranslatedBatchesFound);
        Assert.Empty(previewValidEnvelope.ParseErrors);
    }

    [Fact]
    public void DualLocationConflictAndUnmappedExtraFilesAreFlaggedInParseErrors()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, BuildTwoBatchEntries(20, 5));

        string packDir = ws.PathOf("dual-and-extra");
        var export = ChatBridge.ExportAgentPack(store, packDir, batchSize: 20);
        var validB1 = BuildValidBatchReply(export.BatchFiles[0], "ترجمة");

        // Place batch-001.json in BOTH translated/ AND pack root -> conflict error, 0 silent winner
        string translatedReply = Path.Combine(packDir, "translated", "batch-001.json");
        string rootReply = Path.Combine(packDir, "batch-001.json");
        File.WriteAllText(translatedReply, JsonSerializer.Serialize(validB1));
        File.WriteAllText(rootReply, JsonSerializer.Serialize(BuildValidBatchReply(export.BatchFiles[0], "بديل")));

        // Also place a renamed/extra json file in translated/
        File.WriteAllText(
            Path.Combine(packDir, "translated", "batch_001_renamed.json"),
            JsonSerializer.Serialize(validB1));

        var preview = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(0, preview.ReadyCount);
        Assert.False(preview.CanApply);
        Assert.Equal(0, preview.TranslatedBatchesFound);
        Assert.Contains(preview.ParseErrors, err => err.Contains("batch-001.json", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(preview.ParseErrors, err => err.Contains("batch_001_renamed.json", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LegacyAgentPackV1RemainsReadableAndRejectsOversizedUnexpectedKeys()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, new Dictionary<string, string>
        {
            ["a1"] = "Start Mission",
            ["a2"] = "Abort Mission",
            ["b1"] = "Open Map",
            ["b2"] = "Close Map"
        });

        var settings = new ProjectSettings(store);
        var units = store.Units(limit: -1).OrderBy(u => u.Locator, StringComparer.Ordinal).ToList();
        Assert.Equal(4, units.Count);

        string legacyDir = ws.PathOf("legacy-v1-pack");
        Directory.CreateDirectory(Path.Combine(legacyDir, "batches"));
        Directory.CreateDirectory(Path.Combine(legacyDir, "translated"));

        // Hand-crafted pre-P1-05 manifest (no packId, no batchFingerprint, no scanVersion, per-batch WireId "1".."2")
        var legacyManifest = new
        {
            format = ChatBridge.AgentPackFormat,
            engine = settings.ScannedEngine,
            sourceScope = settings.SourceScope,
            totalUnits = 4,
            batchSize = 2,
            createdUtc = DateTimeOffset.UtcNow,
            unitFilter = "pending",
            batches = new[]
            {
                new
                {
                    batchIndex = 1,
                    inputFile = "batches/batch-001.json",
                    outputFile = "translated/batch-001.json",
                    section = "strings.json",
                    entries = new[]
                    {
                        new { wireId = "1", unitId = units[0].Id, revision = units[0].Revision, source = units[0].Source, tokenMap = new Dictionary<string, string>(), context = units[0].Context, locator = units[0].Locator },
                        new { wireId = "2", unitId = units[1].Id, revision = units[1].Revision, source = units[1].Source, tokenMap = new Dictionary<string, string>(), context = units[1].Context, locator = units[1].Locator }
                    }
                },
                new
                {
                    batchIndex = 2,
                    inputFile = "batches/batch-002.json",
                    outputFile = "translated/batch-002.json",
                    section = "strings.json",
                    entries = new[]
                    {
                        new { wireId = "1", unitId = units[2].Id, revision = units[2].Revision, source = units[2].Source, tokenMap = new Dictionary<string, string>(), context = units[2].Context, locator = units[2].Locator },
                        new { wireId = "2", unitId = units[3].Id, revision = units[3].Revision, source = units[3].Source, tokenMap = new Dictionary<string, string>(), context = units[3].Context, locator = units[3].Locator }
                    }
                }
            }
        };
        File.WriteAllText(Path.Combine(legacyDir, "manifest.json"), JsonSerializer.Serialize(legacyManifest));

        // 1. Oversized 6-key reply into 2-entry legacy batch must be rejected (no silent drop of keys 3..6)
        string b1ReplyPath = Path.Combine(legacyDir, "translated", "batch-001.json");
        File.WriteAllText(b1ReplyPath, """{"1":"أ","2":"ب","3":"ج","4":"د","5":"هـ","6":"و"}""");
        var oversizedPreview = ChatBridge.PreviewAgentPackImport(store, legacyDir);
        Assert.Equal(0, oversizedPreview.ReadyCount);
        Assert.Equal(0, oversizedPreview.TranslatedBatchesFound);
        Assert.Single(oversizedPreview.ParseErrors);

        // 2. Partial valid legacy reply {"1":"ابدأ المهمة"} works cleanly
        File.WriteAllText(b1ReplyPath, """{"1":"ابدأ المهمة"}""");
        var partialPreview = ChatBridge.PreviewAgentPackImport(store, legacyDir);
        Assert.Empty(partialPreview.ParseErrors);
        Assert.Equal(1, partialPreview.TranslatedBatchesFound);
        Assert.Equal(1, partialPreview.ReadyCount);
        Assert.Equal(1, partialPreview.MissingEntriesByBatch[1]);
        Assert.Equal(1, ChatBridge.ApplyAgentPack(store, partialPreview).AppliedCount);

        // 3. Complete batch 1 + legacy root fallback for batch 2 + revision idempotency
        File.WriteAllText(b1ReplyPath, """{"1":"ابدأ المهمة","2":"ألغِ المهمة"}""");
        File.WriteAllText(Path.Combine(legacyDir, "batch-002.json"), """{"1":"افتح الخريطة","2":"أغلق الخريطة"}""");
        var incrementalPreview = ChatBridge.PreviewAgentPackImport(store, legacyDir);
        Assert.Empty(incrementalPreview.ParseErrors);
        Assert.Equal(2, incrementalPreview.TranslatedBatchesFound);
        Assert.Equal(1, incrementalPreview.StaleOrAlreadyTranslatedCount);
        Assert.Equal(3, incrementalPreview.ReadyCount);
        Assert.Equal(3, ChatBridge.ApplyAgentPack(store, incrementalPreview).AppliedCount);
    }

    [Fact]
    public void EmptySourceScopeRescanAndTamperedManifestAreRejectedAtPreview()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, BuildTwoBatchEntries(20, 5));

        string packDir = ws.PathOf("tamper-pack");
        ChatBridge.ExportAgentPack(store, packDir, batchSize: 20);
        string manifestPath = Path.Combine(packDir, "manifest.json");
        string originalManifestJson = File.ReadAllText(manifestPath);

        // 1. Empty SourceScope rejected when project has an active source
        var emptyScopeDoc = JsonNode.Parse(originalManifestJson)!.AsObject();
        emptyScopeDoc["sourceScope"] = "";
        File.WriteAllText(manifestPath, emptyScopeDoc.ToJsonString());
        Assert.Throws<InvalidDataException>(() => ChatBridge.PreviewAgentPackImport(store, packDir));

        // 2. Tampered batchFingerprint rejected
        var badFpDoc = JsonNode.Parse(originalManifestJson)!.AsObject();
        badFpDoc["batches"]![0]!["batchFingerprint"] = "ffffffff";
        File.WriteAllText(manifestPath, badFpDoc.ToJsonString());
        Assert.Throws<InvalidDataException>(() => ChatBridge.PreviewAgentPackImport(store, packDir));

        // 3. Duplicate WireId shared across two batches in correlated pack rejected
        var dupWireDoc = JsonNode.Parse(originalManifestJson)!.AsObject();
        string b1FirstWireId = dupWireDoc["batches"]![0]!["entries"]![0]!["wireId"]!.GetValue<string>();
        dupWireDoc["batches"]![1]!["entries"]![0]!["wireId"] = b1FirstWireId;
        File.WriteAllText(manifestPath, dupWireDoc.ToJsonString());
        Assert.Throws<InvalidDataException>(() => ChatBridge.PreviewAgentPackImport(store, packDir));

        // 3b. Tampered entry source inside manifest (fingerprint mismatch) rejected
        var badSourceDoc = JsonNode.Parse(originalManifestJson)!.AsObject();
        badSourceDoc["batches"]![0]!["entries"]![0]!["source"] = "Tampered source string";
        File.WriteAllText(manifestPath, badSourceDoc.ToJsonString());
        Assert.Throws<InvalidDataException>(() => ChatBridge.PreviewAgentPackImport(store, packDir));

        // 4. Restore valid manifest, then simulate rescan between export and preview -> rejected
        File.WriteAllText(manifestPath, originalManifestJson);
        new ProjectSettings(store).TouchScanVersion();
        Assert.Throws<InvalidDataException>(() => ChatBridge.PreviewAgentPackImport(store, packDir));
    }

    [Fact]
    public void ValidMultiBatchIncrementalRecoveryAndCopyPasteNumericWireIdsPreserved()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, BuildTwoBatchEntries(20, 5));

        // Copy-Paste mode still uses numeric "1".."N" wire IDs untouched
        var copyPasteBatch = ChatBridge.CreateBatch(store, batchSize: 3);
        Assert.Equal(["1", "2", "3"], copyPasteBatch.Entries.Select(e => e.WireId).ToArray());
        var copyPasteParsed = ChatBridge.ParseReply(copyPasteBatch, """{"1":"أهلاً __LOCARA_0__","2":"اجمع __LOCARA_0__","3":"سطر ٣"}""", "generic");
        Assert.True(copyPasteParsed.IsValid);
        Assert.Equal(3, copyPasteParsed.Items.Count);

        // Export Agent Pack and verify distinct pack-unique wire IDs and updated instructions
        string packDir = ws.PathOf("valid-recovery-pack");
        var export = ChatBridge.ExportAgentPack(store, packDir, batchSize: 20);
        var b1Ids = ReadBatchEntries(export.BatchFiles[0]).Select(e => e.Id).ToList();
        var b2Ids = ReadBatchEntries(export.BatchFiles[1]).Select(e => e.Id).ToList();
        Assert.Empty(b1Ids.Intersect(b2Ids, StringComparer.Ordinal));
        Assert.All(b1Ids, id => Assert.StartsWith("b001-", id, StringComparison.Ordinal));
        Assert.All(b2Ids, id => Assert.StartsWith("b002-", id, StringComparison.Ordinal));

        string instructions = File.ReadAllText(Path.Combine(packDir, "INSTRUCTIONS.md"));
        Assert.Contains("b001-", instructions, StringComparison.Ordinal);

        // Partial batch 1 (first 10 entries) + complete batch 2 (all 5 entries)
        var fullB1Reply = BuildValidBatchReply(export.BatchFiles[0], "شمال");
        var partialB1Reply = fullB1Reply.Take(10).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var fullB2Reply = BuildValidBatchReply(export.BatchFiles[1], "جنوب");

        File.WriteAllText(Path.Combine(packDir, "translated", "batch-001.json"), JsonSerializer.Serialize(partialB1Reply));
        File.WriteAllText(Path.Combine(packDir, "translated", "batch-002.json"), JsonSerializer.Serialize(fullB2Reply));

        var preview1 = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Empty(preview1.ParseErrors);
        Assert.Equal(2, preview1.TranslatedBatchesFound);
        Assert.Equal(15, preview1.ReadyCount);
        Assert.Equal(10, preview1.MissingEntriesByBatch[1]);

        var apply1 = ChatBridge.ApplyAgentPack(store, preview1, autoApprove: true);
        Assert.Equal(15, apply1.AppliedCount);
        Assert.Equal(15, apply1.ApprovedCount);
        Assert.Equal(15, apply1.NewlyApprovedPairs.Count);
        Assert.All(apply1.NewlyApprovedPairs.Where(p => p.Source.Contains("South", StringComparison.Ordinal)),
            pair => Assert.StartsWith("جنوب", pair.Target, StringComparison.Ordinal));

        // Complete remaining 10 entries in batch 1 and re-import -> revision idempotency skips 15, saves 10
        File.WriteAllText(Path.Combine(packDir, "translated", "batch-001.json"), JsonSerializer.Serialize(fullB1Reply));
        var preview2 = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Empty(preview2.ParseErrors);
        Assert.Equal(15, preview2.StaleOrAlreadyTranslatedCount);
        Assert.Equal(10, preview2.ReadyCount);

        var apply2 = ChatBridge.ApplyAgentPack(store, preview2, autoApprove: true);
        Assert.Equal(10, apply2.AppliedCount);
        Assert.Equal(10, apply2.ApprovedCount);
        Assert.All(store.Units(limit: -1), u => Assert.Equal("approved", u.Status));
    }

    [Theory]
    [InlineData("../evil.json")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("batches/batch-001.json")]
    [InlineData("manifest.json")]
    [InlineData("translated/manifest.json")]
    [InlineData("INSTRUCTIONS.md")]
    [InlineData("Z:/evil/batch-001.json")]
    public void ManifestOutputFilePathTraversalDotSegmentsAndReservedNamesAreRejected(string badOutputFile)
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, BuildTwoBatchEntries(20, 0));

        string packDir = ws.PathOf("bad-output-file");
        ChatBridge.ExportAgentPack(store, packDir, batchSize: 20);
        string manifestPath = Path.Combine(packDir, "manifest.json");

        var doc = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        doc["batches"]![0]!["outputFile"] = badOutputFile;
        File.WriteAllText(manifestPath, doc.ToJsonString());

        Assert.Throws<InvalidDataException>(() => ChatBridge.PreviewAgentPackImport(store, packDir));
    }

    [Fact]
    public void ArrayRepliesEnvelopeVariantsMarkdownThinkAndConflictingTranslationFieldsHandledStrictly()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, BuildTwoBatchEntries(20, 5));

        string packDir = ws.PathOf("array-and-edge-pack");
        var export = ChatBridge.ExportAgentPack(store, packDir, batchSize: 20);
        string reply1Path = Path.Combine(packDir, "translated", "batch-001.json");

        var b1Entries = ReadBatchEntries(export.BatchFiles[0]);
        var b2Entries = ReadBatchEntries(export.BatchFiles[1]);
        var validB1Map = BuildValidBatchReply(export.BatchFiles[0], "صالح");

        using var b1Doc = JsonDocument.Parse(File.ReadAllText(export.BatchFiles[0]));
        string packId = b1Doc.RootElement.GetProperty("packId").GetString() ?? "";
        string batch1Fp = b1Doc.RootElement.GetProperty("batchFingerprint").GetString() ?? "";

        // 1. Valid JSON array with "text" + single "translation" field -> accepted
        var arrayWithText = b1Entries.Select((e, i) => new
        {
            id = e.Id,
            text = e.Text,
            translation = validB1Map[e.Id]
        }).ToArray();
        File.WriteAllText(reply1Path, JsonSerializer.Serialize(arrayWithText));
        var pArray = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Empty(pArray.ParseErrors);
        Assert.Equal(1, pArray.TranslatedBatchesFound);
        Assert.Equal(20, pArray.ReadyCount);

        // 2. Valid wrapped envelope with array translations -> accepted
        File.WriteAllText(reply1Path, JsonSerializer.Serialize(new
        {
            packId,
            batch = 1,
            batchFingerprint = batch1Fp,
            translations = arrayWithText
        }));
        var pWrappedArray = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Empty(pWrappedArray.ParseErrors);
        Assert.Equal(1, pWrappedArray.TranslatedBatchesFound);
        Assert.Equal(20, pWrappedArray.ReadyCount);

        // 3. Valid markdown-fenced reply with <think>...</think> preamble -> accepted
        string thinkAndFence = "<think>Analyzing batch 1 carefully...</think>\nHere is the translation:\n```json\n"
            + JsonSerializer.Serialize(validB1Map)
            + "\n```";
        File.WriteAllText(reply1Path, thinkAndFence);
        var pThink = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Empty(pThink.ParseErrors);
        Assert.Equal(1, pThink.TranslatedBatchesFound);
        Assert.Equal(20, pThink.ReadyCount);

        // 4. Rejections: duplicate/conflicting translation fields, bad ids, non-string value, extra envelope keys, string/alias batch mismatch, concatenated foreign key
        string id0 = b1Entries[0].Id;
        string id1 = b1Entries[1].Id;
        string foreignId = b2Entries[0].Id;
        string[] rejectedPayloads =
        [
            // Duplicate "translation" field in array item
            $"[{{\"id\":\"{id0}\",\"translation\":\"أ\",\"translation\":\"ب\"}}]",
            // Conflicting "translation" + "target" in array item
            $"[{{\"id\":\"{id0}\",\"translation\":\"أ\",\"target\":\"ب\"}}]",
            // Conflicting "translation" + "target" in nested object map value
            $"{{\"{id0}\":{{\"translation\":\"أ\",\"target\":\"ب\"}}}}",
            // Missing "id" in array item
            "[{\"translation\":\"أ\"}]",
            // Null "id" in array item
            "[{\"id\":null,\"translation\":\"أ\"}]",
            // Duplicate "id" across array items
            $"[{{\"id\":\"{id0}\",\"translation\":\"أ\"}},{{\"id\":\"{id0}\",\"translation\":\"ب\"}}]",
            // Non-string translation value in flat map
            $"{{\"{id0}\":12345}}",
            // Non-string translation value in array item
            $"[{{\"id\":\"{id0}\",\"translation\":12345}}]",
            // Envelope with valid translations + unexpected extra top-level key
            JsonSerializer.Serialize(new { packId, batch = 1, batchFingerprint = batch1Fp, extraKey = "unexpected", translations = validB1Map }),
            // Envelope with string "batch": "2" mismatch
            JsonSerializer.Serialize(new { packId, batch = "2", batchFingerprint = batch1Fp, translations = validB1Map }),
            // Envelope with "batchIndex": 2 mismatch
            JsonSerializer.Serialize(new { packId, batchIndex = 2, batchFingerprint = batch1Fp, translations = validB1Map }),
            // Concatenated JSON objects where second object contains a foreign key from batch 2
            $"{{\"{id0}\":\"أهلاً __LOCARA_0__\",\"{id1}\":\"اجمع __LOCARA_0__\"}}\n{{\"{foreignId}\":\"عنصر من الدفعة الثانية\"}}"
        ];

        foreach (string payload in rejectedPayloads)
        {
            File.WriteAllText(reply1Path, payload);
            var preview = ChatBridge.PreviewAgentPackImport(store, packDir);
            Assert.Equal(0, preview.ReadyCount);
            Assert.Equal(0, preview.TranslatedBatchesFound);
            Assert.Single(preview.ParseErrors);
        }
    }

    [Fact]
    public void DualLocationConflictFlaggedEvenWhenTranslatedFileIsEmptyWhitespace()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, BuildTwoBatchEntries(20, 0));

        string packDir = ws.PathOf("dual-whitespace");
        var export = ChatBridge.ExportAgentPack(store, packDir, batchSize: 20);
        var validB1 = BuildValidBatchReply(export.BatchFiles[0], "ترجمة");

        // translated/batch-001.json is whitespace-only while pack root batch-001.json has valid content
        File.WriteAllText(Path.Combine(packDir, "translated", "batch-001.json"), "   \r\n  ");
        File.WriteAllText(Path.Combine(packDir, "batch-001.json"), JsonSerializer.Serialize(validB1));

        var preview = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(0, preview.ReadyCount);
        Assert.False(preview.CanApply);
        Assert.Equal(0, preview.TranslatedBatchesFound);
        Assert.Single(preview.ParseErrors);
        Assert.Contains("batch-001.json", preview.ParseErrors[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ConcurrentEditAndRescanBetweenPreviewAndApplyProtectRowsAndRollBack()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, new Dictionary<string, string>
        {
            ["u1"] = "Start Adventure",
            ["u2"] = "Load Save",
            ["u3"] = "Exit Menu"
        });

        string packDir = ws.PathOf("concurrency-pack");
        var export = ChatBridge.ExportAgentPack(store, packDir, batchSize: 20);
        File.WriteAllText(
            Path.Combine(packDir, "translated", "batch-001.json"),
            JsonSerializer.Serialize(BuildValidBatchReply(export.BatchFiles[0], "دفعة")));

        var preview = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(3, preview.ReadyCount);

        // 1. Concurrent edit to u1 between Preview and Apply -> u1 skipped as stale, u2 & u3 saved cleanly
        var editedUnit = store.FindUnit(preview.Items[0].Unit.Id);
        editedUnit.Target = "تعديل يدوي متزامن";
        store.Save(editedUnit, approve: false, pendingOnly: false);

        var applied = ChatBridge.ApplyAgentPack(store, preview, autoApprove: false);
        Assert.Equal(2, applied.AppliedCount);
        Assert.Equal(1, applied.SkippedStaleCount);
        Assert.Equal("تعديل يدوي متزامن", store.FindUnit(editedUnit.Id).Target);

        // 2. Rescan between Preview and Apply -> throws InvalidOperationException and rolls back
        var secondPackDir = ws.PathOf("rescan-apply-pack");
        var export2 = ChatBridge.ExportAgentPack(store, secondPackDir, batchSize: 20, unitFilter: ChatBridgeUnitFilter.AllUnits);
        File.WriteAllText(
            Path.Combine(secondPackDir, "translated", "batch-001.json"),
            JsonSerializer.Serialize(BuildValidBatchReply(export2.BatchFiles[0], "تحديث")));
        var preview2 = ChatBridge.PreviewAgentPackImport(store, secondPackDir);
        Assert.Equal(3, preview2.ReadyCount);

        new ProjectSettings(store).TouchScanVersion();
        Assert.Throws<InvalidOperationException>(() => ChatBridge.ApplyAgentPack(store, preview2, autoApprove: true));
        Assert.Equal("تعديل يدوي متزامن", store.FindUnit(editedUnit.Id).Target);
    }

    [Fact]
    public void InvalidUtf8InOneBatchReplyRecordsPerBatchErrorWhileValidSiblingBatchesParse()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, BuildTwoBatchEntries(20, 20));

        string packDir = ws.PathOf("bad-utf8-sibling-pack");
        var export = ChatBridge.ExportAgentPack(store, packDir, batchSize: 20);
        Assert.Equal(2, export.BatchCount);

        // Batch 1 has invalid UTF-8 byte (0xE9); Batch 2 is a valid UTF-8 translated reply
        byte[] corruptReply = [.. "{\"b001\":\"Caf"u8.ToArray(), 0xE9, .. "\"}"u8.ToArray()];
        File.WriteAllBytes(Path.Combine(packDir, "translated", "batch-001.json"), corruptReply);
        File.WriteAllText(
            Path.Combine(packDir, "translated", "batch-002.json"),
            JsonSerializer.Serialize(BuildValidBatchReply(export.BatchFiles[1], "جنوب سليم")));

        var preview = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(1, preview.TranslatedBatchesFound);
        Assert.Equal(20, preview.ReadyCount);
        Assert.True(preview.CanApply);
        Assert.Single(preview.ParseErrors);
        Assert.Contains("batch-001.json", preview.ParseErrors[0], StringComparison.OrdinalIgnoreCase);

        var applied = ChatBridge.ApplyAgentPack(store, preview, autoApprove: false);
        Assert.Equal(20, applied.AppliedCount);
        var allUnits = store.Units(limit: -1);
        Assert.Equal(20, allUnits.Count(u => u.Status == "translated"));
        Assert.Equal(20, allUnits.Count(u => u.Status == "pending" && u.Target == ""));
    }
}

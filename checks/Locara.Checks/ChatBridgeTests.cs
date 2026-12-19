using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class ChatBridgeTests
{
    private static string[] ReadBatchIds(string batchFilePath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(batchFilePath));
        return doc.RootElement.GetProperty("entries")
            .EnumerateArray()
            .Select(e => e.GetProperty("id").GetString() ?? "")
            .ToArray();
    }

    private static ProjectStore CreateScannedProject(TempWorkspace ws, Dictionary<string, string> entries, string engine = "generic")
    {
        string sourceDir = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        File.WriteAllText(Path.Combine(sourceDir, "strings.json"), JsonSerializer.Serialize(entries));
        string projDir = ws.PathOf("proj");
        var store = ProjectStore.Create(projDir, "ChatBridgeTest", sourceDir, engine);
        new ProjectService(store).Scan();
        return store;
    }

    [Fact]
    public void CreateBatchMasksTokensFiltersRelevantGlossaryAndIncludesWorldBriefAndContinuity()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, new Dictionary<string, string>
        {
            ["line_1"] = "Hello {player}, welcome to Astral Haven!",
            ["line_2"] = "Press %d to open inventory."
        });

        var settings = new ProjectSettings(store)
        {
            WorldBrief = "عالم خيال علمي يدور في محطة فضائية مهجورة.",
            PlayerAddress = PlayerAddressMode.Feminine
        };
        store.Glossary("Astral Haven", "ملاذ النجوم");
        store.Glossary("Unrelated Boss", "الزعيم الغائب");

        var prev = new List<ContextLine>
        {
            new("Docking complete.", "اكتمل الإرساء.", "AI")
        };

        var batch = ChatBridge.CreateBatch(store, batchSize: 40, previousContext: prev);

        Assert.Equal(2, batch.TotalPendingInScope);
        Assert.Equal(1, batch.EstimatedTotalBatches);
        Assert.Equal(2, batch.Entries.Count);
        Assert.Equal(["1", "2"], batch.Entries.Select(e => e.WireId).ToArray());

        // Tokens masked cleanly
        Assert.Contains("__LOCARA_0__", batch.Entries[0].MaskedSource);
        Assert.Contains("__LOCARA_0__", batch.Entries[1].MaskedSource);
        Assert.Equal("{player}", batch.Entries[0].TokenMap["__LOCARA_0__"]);
        Assert.Equal("%d", batch.Entries[1].TokenMap["__LOCARA_0__"]);

        // Only relevant glossary terms included
        Assert.True(batch.RelevantGlossary.ContainsKey("Astral Haven"));
        Assert.False(batch.RelevantGlossary.ContainsKey("Unrelated Boss"));

        // Prompt includes world brief, feminine player address rule, and prior context
        Assert.Contains("محطة فضائية مهجورة", batch.PromptText);
        Assert.Contains("أنتِ", batch.PromptText);
        Assert.Contains("Docking complete.", batch.PromptText);
        Assert.Contains("ملاذ النجوم", batch.PromptText);
        Assert.DoesNotContain("الزعيم الغائب", batch.PromptText);
        Assert.True(batch.EstimatedPromptTokens > 0);
    }

    [Fact]
    public void ParseReplyHandlesMarkdownFencesProsePartialRepliesAndRestoresTokens()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, new Dictionary<string, string>
        {
            ["line_1"] = "Hello {player}, enter Astral Haven.",
            ["line_2"] = "Press %d to continue.",
            ["line_3"] = "Exit Game"
        });
        store.Glossary("Astral Haven", "ملاذ النجوم");

        var batch = ChatBridge.CreateBatch(store, batchSize: 40);
        string rawReply = """
            إليك الترجمة المطلوبة بصيغة JSON:

            ```json
            {
              "1": "أهلاً __LOCARA_0__، ادخلي إلى القلعة الفضائية.",
              "2": "اضغطي للمتابعة."
            }
            ```

            بالتوفيق!
            """;

        var parsed = ChatBridge.ParseReply(batch, rawReply, "generic", store.Glossary());

        Assert.True(parsed.IsValid);
        Assert.Equal("", parsed.Error);
        Assert.Equal(["3"], parsed.MissingWireIds);
        Assert.Equal(2, parsed.Items.Count);

        // Item 1: token {player} restored, glossary violation flagged ("ملاذ النجوم" missing)
        var item1 = parsed.Items[0];
        Assert.Equal("1", item1.WireId);
        Assert.Contains("{player}", item1.Target);
        Assert.False(item1.HasTokenError);
        Assert.NotEmpty(item1.GlossaryWarning);

        // Item 2: missing __LOCARA_0__ -> HasTokenError
        var item2 = parsed.Items[1];
        Assert.Equal("2", item2.WireId);
        Assert.True(item2.HasTokenError);
    }

    [Fact]
    public void ApplySavesPendingUnitsSkipsTokenErrorsAndStaleRevisionsAndAdvancesNextBatch()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, new Dictionary<string, string>
        {
            ["a_1"] = "Start Game",
            ["a_2"] = "Load %d",
            ["a_3"] = "Options",
            ["a_4"] = "Credits"
        });

        // Batch 1 of size 3 -> a_1, a_2, a_3
        var batch1 = ChatBridge.CreateBatch(store, batchSize: 3);
        Assert.Equal(4, batch1.TotalPendingInScope);
        Assert.Equal(2, batch1.EstimatedTotalBatches);
        Assert.Equal(3, batch1.Entries.Count);

        // Simulate concurrent edit on a_3 before Apply
        var concurrent = store.UnitsById(batch1.Entries[2].Unit.Id)!;
        concurrent.Target = "إعدادات معدّلة يدوياً";
        store.Save(concurrent, approve: false, pendingOnly: false);

        string reply = """
            {
              "1": "ابدأ اللعبة",
              "2": "تحميل",
              "3": "الخيارات"
            }
            """;
        var parsed = ChatBridge.ParseReply(batch1, reply, "generic", store.Glossary());
        var applyResult = ChatBridge.Apply(store, parsed, autoApprove: true, skipTokenErrors: true);

        // a_1 saved & approved; a_2 skipped (token error); a_3 skipped (stale revision)
        Assert.Equal(1, applyResult.AppliedCount);
        Assert.Equal(1, applyResult.ApprovedCount);
        Assert.Equal(1, applyResult.SkippedTokenErrorCount);
        Assert.Equal(1, applyResult.SkippedStaleCount);
        Assert.Single(applyResult.NewlyApprovedPairs);
        Assert.Equal(("Start Game", "ابدأ اللعبة"), applyResult.NewlyApprovedPairs[0]);

        var savedA1 = store.UnitsById(batch1.Entries[0].Unit.Id)!;
        Assert.Equal("approved", savedA1.Status);
        Assert.Equal("ابدأ اللعبة", savedA1.Target);

        // Next batch now has a_2 (still pending) and a_4
        var batch2 = ChatBridge.CreateBatch(store, batchSize: 3);
        Assert.Equal(2, batch2.TotalPendingInScope);
        Assert.Equal(2, batch2.Entries.Count);
    }

    [Fact]
    public void ExportAgentPackCreatesManifestBatchesAndInstructionsWithoutSecretsOrLocalPaths()
    {
        using var ws = new TempWorkspace();
        var entries = new Dictionary<string, string>();
        for (int i = 1; i <= 25; i++)
            entries[$"k_{i:00}"] = i == 1 ? "Welcome {player} to Astral Haven!" : $"Dialogue line {i}";

        using var store = CreateScannedProject(ws, entries);
        new ProjectSettings(store)
        {
            WorldBrief = "عالم فانتازيا فضائية غامضة.",
            PlayerAddress = PlayerAddressMode.Feminine
        };
        store.Glossary("Astral Haven", "ملاذ النجوم");
        store.Glossary("Unused Term", "مصطلح غير مستخدم");

        string packDir = ws.PathOf("agent-pack");
        var export = ChatBridge.ExportAgentPack(store, packDir, batchSize: 20);

        Assert.Equal(25, export.TotalUnits);
        Assert.Equal(2, export.BatchCount);
        Assert.Equal(20, export.BatchSize);
        Assert.Equal(2, export.BatchFiles.Count);
        Assert.True(File.Exists(Path.Combine(packDir, "manifest.json")));
        Assert.True(File.Exists(Path.Combine(packDir, "INSTRUCTIONS.md")));
        Assert.True(Directory.Exists(Path.Combine(packDir, "translated")));

        string instructions = File.ReadAllText(Path.Combine(packDir, "INSTRUCTIONS.md"));
        Assert.Contains("عالم فانتازيا فضائية غامضة", instructions);
        Assert.Contains("أنتِ", instructions);
        Assert.DoesNotContain(packDir, instructions, StringComparison.OrdinalIgnoreCase);

        using var b1 = JsonDocument.Parse(File.ReadAllText(export.BatchFiles[0]));
        Assert.Equal(20, b1.RootElement.GetProperty("entries").GetArrayLength());
        Assert.Contains("__LOCARA_0__", b1.RootElement.GetProperty("entries")[0].GetProperty("text").GetString());
        Assert.Equal("ملاذ النجوم", b1.RootElement.GetProperty("glossary").GetProperty("Astral Haven").GetString());
        Assert.False(b1.RootElement.GetProperty("glossary").TryGetProperty("Unused Term", out _));

        using var b2 = JsonDocument.Parse(File.ReadAllText(export.BatchFiles[1]));
        Assert.Equal(5, b2.RootElement.GetProperty("entries").GetArrayLength());
        Assert.False(b2.RootElement.TryGetProperty("glossary", out _));
    }

    [Fact]
    public void PreviewAndApplyAgentPackSupportsPartialAndIncrementalImportsWithValidation()
    {
        using var ws = new TempWorkspace();
        var entries = new Dictionary<string, string>();
        for (int i = 1; i <= 25; i++)
        {
            entries[$"line_{i:00}"] = i switch
            {
                1 => "Enter Astral Haven, {player}",
                2 => "Press %d to continue.",
                3 => "Visit Astral Haven",
                _ => $"Line {i}"
            };
        }

        using var store = CreateScannedProject(ws, entries);
        store.Glossary("Astral Haven", "ملاذ النجوم");

        string packDir = ws.PathOf("agent-pack");
        var export = ChatBridge.ExportAgentPack(store, packDir, batchSize: 20);
        Assert.Equal(2, export.BatchCount);

        // Agent translates batch 1 only (leaving batch 2 missing):
        // entry 1 -> valid with restored token & glossary
        // entry 2 -> broken token (missing __LOCARA_0__)
        // entry 3 -> glossary violation ("الملاذ" instead of "ملاذ النجوم")
        var b1Ids = ReadBatchIds(export.BatchFiles[0]);
        var batch1Reply = new Dictionary<string, string>
        {
            [b1Ids[0]] = "ادخلي إلى ملاذ النجوم، __LOCARA_0__",
            [b1Ids[1]] = "اضغطي للمتابعة.",
            [b1Ids[2]] = "زوري الملاذ"
        };
        for (int i = 3; i < b1Ids.Length; i++)
            batch1Reply[b1Ids[i]] = $"السطر {i + 1}";

        File.WriteAllText(
            Path.Combine(packDir, "translated", "batch-001.json"),
            JsonSerializer.Serialize(batch1Reply));

        var preview1 = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(2, preview1.TotalBatchesInPack);
        Assert.Equal(1, preview1.TranslatedBatchesFound);
        Assert.Equal(1, preview1.MissingBatchFiles);
        Assert.Equal(19, preview1.ReadyCount);
        Assert.Equal(1, preview1.TokenErrorCount);
        Assert.Equal(1, preview1.GlossaryWarningCount);
        Assert.Empty(preview1.ParseErrors);
        Assert.True(preview1.CanApply);

        var applied1 = ChatBridge.ApplyAgentPack(store, preview1, autoApprove: true, skipTokenErrors: true);
        Assert.Equal(19, applied1.AppliedCount);
        Assert.Equal(19, applied1.ApprovedCount);
        Assert.Equal(1, applied1.SkippedTokenErrorCount);

        // Now agent translates batch 2 and user re-imports the same folder
        var b2Ids = ReadBatchIds(export.BatchFiles[1]);
        var batch2Reply = new Dictionary<string, string>();
        for (int i = 0; i < b2Ids.Length; i++)
            batch2Reply[b2Ids[i]] = $"السطر الإضافي {i + 1}";
        File.WriteAllText(
            Path.Combine(packDir, "translated", "batch-002.json"),
            JsonSerializer.Serialize(batch2Reply));

        var preview2 = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(2, preview2.TranslatedBatchesFound);
        Assert.Equal(0, preview2.MissingBatchFiles);
        Assert.Equal(19, preview2.StaleOrAlreadyTranslatedCount);
        Assert.Equal(5, preview2.ReadyCount);
        Assert.Equal(1, preview2.TokenErrorCount); // id 2 from batch 1 still pending with broken token

        var applied2 = ChatBridge.ApplyAgentPack(store, preview2, autoApprove: false, skipTokenErrors: true);
        Assert.Equal(5, applied2.AppliedCount);
        Assert.Equal(1, applied2.SkippedTokenErrorCount);
    }

    [Fact]
    public void AgentPackSupportsDraftsAndAllUnitsRetranslationWithRevisionIdempotency()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, new Dictionary<string, string>
        {
            ["u1"] = "Start Game",
            ["u2"] = "Options Menu",
            ["u3"] = "Exit"
        });

        var all = store.Units(limit: -1);
        all[0].Target = "ابدأ";
        store.Save(all[0], approve: true); // approved
        all[1].Target = "قائمة الخيارات القديمة";
        store.Save(all[1], approve: false); // translated (draft)
        all[2].Target = "خروج";
        store.Save(all[2], approve: true); // approved

        var counts = ChatBridge.CountScope(store);
        Assert.Equal(0, counts.Pending);
        Assert.Equal(1, counts.Drafts);
        Assert.Equal(2, counts.Approved);
        Assert.Equal(3, counts.Total);

        string packDir = ws.PathOf("retranslate-pack");
        var export = ChatBridge.ExportAgentPack(store, packDir, batchSize: 50, unitFilter: ChatBridgeUnitFilter.AllUnits);
        Assert.Equal(3, export.TotalUnits);
        Assert.Equal(1, export.BatchCount);

        using var batchDoc = JsonDocument.Parse(File.ReadAllText(export.BatchFiles[0]));
        var batchEntries = batchDoc.RootElement.GetProperty("entries");
        Assert.Equal(3, batchEntries.GetArrayLength());
        Assert.Equal("ابدأ", batchEntries[0].GetProperty("existingTarget").GetString());

        var allIds = ReadBatchIds(export.BatchFiles[0]);
        File.WriteAllText(
            Path.Combine(packDir, "translated", "batch-001.json"),
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                [allIds[0]] = "ابدأ اللعبة",
                [allIds[1]] = "قائمة الخيارات",
                [allIds[2]] = "خروج من اللعبة"
            }));

        var preview1 = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(ChatBridgeUnitFilter.AllUnits, preview1.UnitFilter);
        Assert.Equal(3, preview1.ReadyCount);
        Assert.Equal(0, preview1.StaleOrAlreadyTranslatedCount);

        var applied = ChatBridge.ApplyAgentPack(store, preview1, autoApprove: true);
        Assert.Equal(3, applied.AppliedCount);
        Assert.Equal(3, applied.ApprovedCount);

        var refreshed = store.Units(limit: -1);
        Assert.Contains(refreshed, u => u.Source == "Options Menu" && u.Target == "قائمة الخيارات" && u.Status == "approved");

        // Re-importing the same pack after Revision incremented skips all 3 rows cleanly
        var preview2 = ChatBridge.PreviewAgentPackImport(store, packDir);
        Assert.Equal(0, preview2.ReadyCount);
        Assert.Equal(3, preview2.StaleOrAlreadyTranslatedCount);
    }

    [Theory]
    [InlineData(ChatBridgeUnitFilter.PendingOnly, false)]
    [InlineData(ChatBridgeUnitFilter.PendingOnly, true)]
    [InlineData(ChatBridgeUnitFilter.DraftsForReview, false)]
    [InlineData(ChatBridgeUnitFilter.DraftsForReview, true)]
    [InlineData(ChatBridgeUnitFilter.AllUnits, false)]
    [InlineData(ChatBridgeUnitFilter.AllUnits, true)]
    public void SessionAdvancesAcrossAllFiltersAndReloadsEditorRevisions(ChatBridgeUnitFilter filter, bool approve)
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, new()
        {
            ["line_1"] = "Begin a new game",
            ["line_2"] = "Continue the journey",
            ["line_3"] = "Adjust sound volume",
            ["line_10"] = "Return to main menu"
        });
        var snapshot = store.Units();
        if (filter != ChatBridgeUnitFilter.PendingOnly)
            foreach (var u in store.Units())
            {
                u.Target = "مسودة";
                store.Save(u, false);
            }
        var session = new ChatBridgeSession(snapshot);
        var visited = new HashSet<string>();
        for (int i = 0; i < 4; i++)
        {
            var batch = session.Next(store, filter, 1);
            Assert.Equal(4 - i, batch.TotalPendingInScope);
            var entry = Assert.Single(batch.Entries);
            Assert.True(visited.Add(entry.Unit.Id));
            Assert.Equal(store.FindUnit(entry.Unit.Id).Revision, entry.Unit.Revision);
            var parsed = ChatBridge.ParseReply(batch, """{"1":"البداية"}""", "generic");
            var result = session.Apply(store, parsed, approve);
            Assert.Equal(1, result.AppliedCount);
        }
        Assert.Empty(session.Next(store, filter, 1, refresh: true).Entries);
        Assert.Equal(4, visited.Count);
        Assert.Equal(approve ? 4 : 0, session.Counts.Approved);
    }

    [Fact]
    public void SessionRetainsUnansweredAndChangedRowsAndOnlyCarriesCommittedContext()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, new()
        {
            ["a"] = "Continue journey", ["b"] = "Select %d", ["c"] = "Back to village", ["d"] = "Exit game"
        });
        var session = new ChatBridgeSession();
        var filter = ChatBridgeUnitFilter.AllUnits;
        var batch = session.Next(store, filter, 4);
        var parsed = ChatBridge.ParseReply(batch, """{"1":"المحفوظ","2":"متغير مفقود","3":"سطر متقادم"}""", "generic");
        var concurrent = store.FindUnit(batch.Entries[2].Unit.Id);
        concurrent.Target = "تعديل يدوي";
        store.Save(concurrent, false);
        var applied = session.Apply(store, parsed);
        Assert.Equal(1, applied.AppliedCount);
        Assert.Equal(1, applied.SkippedStaleCount);
        Assert.Equal(1, applied.SkippedTokenErrorCount);
        var next = session.Next(store, filter, 4);
        Assert.Equal(batch.Entries.Skip(1).Select(e => e.Unit.Id), next.Entries.Select(e => e.Unit.Id));
        Assert.Contains("المحفوظ", next.PromptText);
        Assert.Contains("تعديل يدوي", next.PromptText);
        Assert.DoesNotContain("متغير مفقود", next.PromptText);
        Assert.DoesNotContain("سطر متقادم", next.PromptText);
        Assert.Equal(0, session.Apply(store, parsed).AppliedCount);
        Assert.Equal(3, session.Next(store, filter, 4).Entries.Count);
    }

    [Fact]
    public void FailedSaveRollsBackQueueContextAndRowsAndARescanInvalidatesAnOldReply()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, new()
        {
            ["a"] = "New Game", ["b"] = "Continue"
        });
        var session = new ChatBridgeSession();
        var filter = ChatBridgeUnitFilter.AllUnits;
        var batch = session.Next(store, filter, 2);
        var parsed = ChatBridge.ParseReply(batch, """{"1":"البداية","2":"متابعة"}""", "generic");
        store.Execute("""
            CREATE TEMP TRIGGER fail_second BEFORE UPDATE ON units WHEN OLD.source='Continue'
            BEGIN SELECT RAISE(ABORT, 'simulated failure'); END
            """);
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => session.Apply(store, parsed));
        store.Execute("DROP TRIGGER fail_second");
        Assert.All(store.Units(), row => Assert.Equal("pending", row.Status));
        var retry = session.Next(store, filter, 2);
        Assert.Equal(batch.PromptText, retry.PromptText);
        new ProjectSettings(store).TouchScanVersion();
        Assert.Throws<InvalidOperationException>(() => session.Apply(store, parsed));
        Assert.Equal(2, session.Next(store, filter, 2).Entries.Count);
    }

    [Fact]
    public void PackAndCopyPasteShareProgressAndRejectStalePreviews()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, new()
        {
            ["a"] = "New Game", ["b"] = "Continue", ["c"] = "Options"
        });
        var session = new ChatBridgeSession();
        var filter = ChatBridgeUnitFilter.AllUnits;
        var first = session.Next(store, filter, 1);
        session.Apply(store, ChatBridge.ParseReply(first, """{"1":"البداية"}""", "generic"));
        var pack = session.ExportRemaining(store, ws.PathOf("mixed"), 20);
        Assert.Equal(2, pack.TotalUnits);
        var packIds = ReadBatchIds(pack.BatchFiles[0]);
        File.WriteAllText(
            Path.Combine(pack.OutputDirectory, "translated", "batch-001.json"),
            JsonSerializer.Serialize(new Dictionary<string, string> { [packIds[0]] = "متابعة" }));
        var preview = ChatBridge.PreviewAgentPackImport(store, pack.OutputDirectory);
        var result = ChatBridge.ApplyAgentPack(store, preview);
        session.RecordPackImport(preview.UnitFilter, result);
        Assert.Equal("Options", Assert.Single(session.Next(store, filter, 20).Entries).Unit.Source);
        new ProjectSettings(store).TouchScanVersion();
        Assert.Throws<InvalidOperationException>(() => ChatBridge.ApplyAgentPack(store, preview));
    }

    [Fact]
    public void AgentPackReportsPartialRepliesAndRejectsOversizeFiles()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, new()
        {
            ["a"] = "New Game", ["b"] = "Continue", ["c"] = "Options", ["d"] = "Exit Game"
        });
        var pack = ChatBridge.ExportAgentPack(store, ws.PathOf("partial"));
        var packIds = ReadBatchIds(pack.BatchFiles[0]);
        var reply = Path.Combine(pack.OutputDirectory, "translated", "batch-001.json");
        File.WriteAllText(reply, JsonSerializer.Serialize(new Dictionary<string, string> { [packIds[0]] = "البداية" }));
        var preview = ChatBridge.PreviewAgentPackImport(store, pack.OutputDirectory);
        Assert.Equal(0, preview.MissingBatchFiles);
        Assert.Equal(3, preview.MissingEntryCount);
        Assert.Equal(3, preview.MissingEntriesByBatch[1]);
        Assert.Equal(1, ChatBridge.ApplyAgentPack(store, preview).AppliedCount);
        using (var stream = File.OpenWrite(reply)) stream.SetLength(16 * 1024 * 1024 + 1);
        Assert.Throws<InvalidDataException>(() => ChatBridge.PreviewAgentPackImport(store, pack.OutputDirectory));
    }
}

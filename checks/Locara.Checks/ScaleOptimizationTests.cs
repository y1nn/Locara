using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Locara.Core;
using Xunit;
using Xunit.Abstractions;

namespace Locara.Checks;

[Trait("Category", "Slow")]
public sealed class ScaleOptimizationTests(ITestOutputHelper output)
{
    [Fact]
    public void SharedMemory_10kEntries_Small25UnitScope_PrefillsAndSkipsWithExactUseCounts()
    {
        using var ws = new TempWorkspace();
        string tmDb = ws.PathOf("shared-tm-10k.db");

        var seedPairs = new List<(string Source, string Target)>(10_000);
        for (int i = 0; i < 9_995; i++)
        {
            seedPairs.Add((
                $"Menu Action #{i:D5}",
                $"إجراء القائمة رقم {i:D5}"));
        }

        // Special JSON / markup / multiline strings to verify json_each round-trip fidelity
        const string specialSource = "Quotes \" & <color=red>Alert</color>\nLine 2";
        const string specialTarget = "علامات \" و <color=red>تنبيه</color>\nالسطر ٢";
        seedPairs.Add((specialSource, specialTarget));
        seedPairs.Add(("Potion", "جرعة"));
        seedPairs.Add(("Shield", "درع"));

        using var tm = new SharedTranslationMemory(tmDb);

        var swSeed = Stopwatch.StartNew();
        int recordedBase = tm.RecordApproved(seedPairs, engine: "unity");
        // Cross-engine RPG Maker control codes: valid plain text in Unity, missing \. and \| tokens in RPG Maker
        int recordedCrossEngine = tm.RecordApproved([
            (@"Wait\. Ready!", "انتظر استعد!"),
            (@"Hold\| Steady!", "اثبت مكانك!")
        ], engine: "unity");
        swSeed.Stop();

        Assert.Equal(9_998, recordedBase);
        Assert.Equal(2, recordedCrossEngine);

        var statsBefore = tm.GetStats();
        Assert.Equal(10_000, statsBefore.TotalEntries);
        Assert.Equal(10_000, statsBefore.TotalReuses);

        // Create project with 35 pending units; pass only 25 units in scope!
        string gameDir = Directory.CreateDirectory(ws.PathOf("ScopeGame")).FullName;
        var jsonEntries = new Dictionary<string, string>(StringComparer.Ordinal);

        // 16 distinct TM matches + 1 duplicate source ("Menu Action #00005" appears twice -> 17 units) + 1 special = 18 matched units
        for (int i = 0; i < 16; i++)
        {
            int tmIdx = i * 600;
            jsonEntries[$"k_match_{i:D2}"] = $"Menu Action #{tmIdx:D5}";
        }
        jsonEntries["k_match_dup"] = "Menu Action #00000";
        jsonEntries["k_match_special"] = specialSource;

        // 2 token-mismatch skips under rpgmaker engine
        jsonEntries["k_tok_1"] = @"Wait\. Ready!";
        jsonEntries["k_tok_2"] = @"Hold\| Steady!";

        // 2 manual glossary conflict skips
        jsonEntries["k_gloss_1"] = "Potion";
        jsonEntries["k_gloss_2"] = "Shield";

        // 3 unmatched pending units inside the 25-unit scope
        jsonEntries["k_miss_1"] = "Unseen Quest Alpha";
        jsonEntries["k_miss_2"] = "Unseen Quest Beta";
        jsonEntries["k_miss_3"] = "Unseen Quest Gamma";

        // 10 extra TM-matching units OUTSIDE the 25-unit scope (must remain untouched!)
        for (int i = 0; i < 10; i++)
        {
            int outIdx = 50 + i;
            jsonEntries[$"z_out_of_scope_{i:D2}"] = $"Menu Action #{outIdx:D5}";
        }

        File.WriteAllText(
            Path.Combine(gameDir, "ui.json"),
            JsonSerializer.Serialize(jsonEntries),
            Encoding.UTF8);

        using var store = ProjectStore.Create(ws.PathOf("scope-test.locara"), "ScopeGame", gameDir);
        new ProjectService(store).Scan();
        store.Set("scanned_engine", "rpgmaker");

        // Authoritative manual glossary overrides Potion & Shield with different Arabic terms
        store.Glossary("Potion", "إكسير");
        store.Glossary("Shield", "ترس");

        var allUnits = store.Units(limit: -1);
        Assert.Equal(35, allUnits.Count);

        var scope25 = allUnits
            .Where(u => !u.Locator.Contains("z_out_of_scope_", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(25, scope25.Count);

        var swPrefill = Stopwatch.StartNew();
        var result = tm.PrefillProject(store, scope: scope25, autoApprove: true);
        swPrefill.Stop();

        output.WriteLine(
            $"SharedTM 10k seed: {swSeed.Elapsed.TotalMilliseconds:F2} ms | 25-unit scope prefill: {swPrefill.Elapsed.TotalMilliseconds:F2} ms");

        Assert.Equal(18, result.MatchedUnits);
        Assert.Equal(2, result.SkippedTokenMismatches);
        Assert.Equal(2, result.SkippedGlossaryConflicts);
        Assert.True(result.AutoApproved);

        int expectedSavedChars =
            16 * "Menu Action #00000".Length
            + "Menu Action #00000".Length
            + specialSource.Length;
        Assert.Equal(expectedSavedChars, result.SavedCharacters);

        var statsAfter = tm.GetStats();
        Assert.Equal(10_000, statsAfter.TotalEntries);
        Assert.Equal(10_018, statsAfter.TotalReuses);

        var afterUnits = store.Units(limit: -1);
        var byLocator = afterUnits.ToDictionary(u => u.Locator.TrimStart('/'), StringComparer.Ordinal);

        Assert.Equal("approved", byLocator["k_match_00"].Status);
        Assert.Equal("إجراء القائمة رقم 00000", byLocator["k_match_00"].Target);
        Assert.Equal("approved", byLocator["k_match_dup"].Status);
        Assert.Equal("إجراء القائمة رقم 00000", byLocator["k_match_dup"].Target);
        Assert.Equal("approved", byLocator["k_match_special"].Status);
        Assert.Equal(specialTarget, byLocator["k_match_special"].Target);

        Assert.Equal("pending", byLocator["k_tok_1"].Status);
        Assert.Equal("pending", byLocator["k_tok_2"].Status);
        Assert.Equal("pending", byLocator["k_gloss_1"].Status);
        Assert.Equal("pending", byLocator["k_gloss_2"].Status);
        Assert.Equal("pending", byLocator["k_miss_1"].Status);

        // Verify out-of-scope units were never prefilled
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal("pending", byLocator[$"z_out_of_scope_{i:D2}"].Status);
            Assert.Equal("", byLocator[$"z_out_of_scope_{i:D2}"].Target);
        }
    }

    [Fact]
    public void SharedMemory_MultiChunkLookup_And_BoundedWritesAbove2000Matches_PreserveSemantics()
    {
        using var ws = new TempWorkspace();
        string tmDb = ws.PathOf("shared-tm-bounded.db");

        using var tm = new SharedTranslationMemory(tmDb);
        var pairs = Enumerable.Range(0, 2_500)
            .Select(i => ($"Label Item {i:D4}", $"عنصر التسمية {i:D4}"))
            .ToList();
        Assert.Equal(2_500, tm.RecordApproved(pairs));

        // Verify multi-chunk LookupExactMatches across > 500 distinct sources (1,250 sources = 3 chunks)
        var lookupQuery = Enumerable.Range(0, 1_250)
            .Select(i => $"Label Item {i * 2:D4}")
            .Concat(["", "   ", "NonExistent Label", "Label Item 0000"])
            .ToList();
        var lookupMap = tm.LookupExactMatches(lookupQuery);
        Assert.Equal(1_250, lookupMap.Count);
        Assert.Equal("عنصر التسمية 0000", lookupMap["Label Item 0000"]);
        Assert.Equal("عنصر التسمية 2498", lookupMap["Label Item 2498"]);

        // Verify bounded ApplyPendingTranslations (> 2,000 matches in PrefillProject)
        string gameDir = Directory.CreateDirectory(ws.PathOf("LargeGame")).FullName;
        var jsonEntries = new Dictionary<string, string>(2_450, StringComparer.Ordinal);
        for (int i = 0; i < 2_450; i++)
            jsonEntries[$"item_{i:D4}"] = $"Label Item {i:D4}";

        File.WriteAllText(
            Path.Combine(gameDir, "strings.json"),
            JsonSerializer.Serialize(jsonEntries),
            Encoding.UTF8);

        using var store = ProjectStore.Create(ws.PathOf("large-prefill.locara"), "LargeGame", gameDir);
        new ProjectService(store).Scan();

        var sw = Stopwatch.StartNew();
        var prefill = tm.PrefillProject(store, autoApprove: false);
        sw.Stop();
        output.WriteLine($"SharedTM 2,450-unit bounded prefill: {sw.Elapsed.TotalMilliseconds:F2} ms");

        Assert.Equal(2_450, prefill.MatchedUnits);
        Assert.Equal(5_000 - 50, tm.GetStats().TotalReuses); // 2,500 initial + 2,450 prefilled = 4,950
        Assert.All(store.Units(limit: -1), u =>
        {
            Assert.Equal("translated", u.Status);
            Assert.Equal(1, u.Revision);
        });
    }

    [Fact]
    public void GlossaryConsistencyChecker_CompiledGlossary_5000Units_300Terms_Produces100PercentIdenticalResults()
    {
        var manualGlossary = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Mana"] = "مانا",
            ["Shadow Mana"] = "مانا الظل",
            ["Ancient Shadow Mana"] = "مانا الظل القديم",
            ["Elderbrook"] = "إلدربروك",
            ["The Crimson Citadel"] = "القلعة القرمزية",
            ["Health Potion"] = "جرعة الصحة",
            ["Art"] = "فن",
            ["color"] = "لون",
            ["red"] = "أحمر",
            ["  Aether Crystal  "] = "  بلورة الأثير  ",
            [" Sanctuary "] = " ملاذ ",
            ["Library"] = "مكتبة",
            ["Hospital"] = "مستشفى"
        };

        // Pad to 300 valid manual glossary terms of varied lengths and multi-word phrases
        int idx = 0;
        while (manualGlossary.Count < 300)
        {
            idx++;
            string srcTerm = (idx % 3) switch
            {
                0 => $"Guild Rank {idx}",
                1 => $"RelicOfDawn{idx}",
                _ => $" Arcane Shard {idx} "
            };
            string arTerm = (idx % 3) switch
            {
                0 => $"رتبة النقابة {idx}",
                1 => $"أثر الفجر {idx}",
                _ => $"شظية السحر {idx}"
            };
            manualGlossary[srcTerm] = arTerm;
        }
        Assert.Equal(300, manualGlossary.Count);

        var swCompile = Stopwatch.StartNew();
        var compiled = GlossaryConsistencyChecker.Compile(manualGlossary);
        swCompile.Stop();
        Assert.Equal(300, compiled.Count);
        Assert.False(compiled.IsEmpty);

        // Generate 5,000 diverse units covering clean hits, morphological variants, masked tags, exact matches, and multi-term violations
        var units = new List<Unit>(5_000);
        for (int i = 0; i < 5_000; i++)
        {
            string source;
            string target;
            string status = "approved";

            switch (i % 10)
            {
                case 0:
                    // Clean multi-term match with morphological normalization (bare Alef + stripped ال stem + tashkeel)
                    source = $"Welcome to Elderbrook inside The Crimson Citadel ({i}).";
                    target = $"أهلاً بك في الدربروك داخل قلعه قرمزية ({i}).";
                    break;
                case 1:
                    // Overlapping multi-word hierarchy violation (Ancient Shadow Mana -> violates all 3 nested terms in descending length order!)
                    source = $"Channel your Ancient Shadow Mana now #{i}.";
                    target = $"وجّه طاقتك الغامضة الآن #{i}.";
                    break;
                case 2:
                    // Masked HTML tag tokens ("color" and "red") + partial word ("Art" inside "Party") -> 0 violations!
                    source = $"<color=red>Start</color> the Party at stage {i}!";
                    target = $"<color=red>ابدأ</color> الحفلة في المرحلة {i}!";
                    break;
                case 3:
                    // Exact source match violation (case-insensitive trimmed exact term)
                    source = (i % 2 == 0) ? "mana" : "  Aether Crystal  ";
                    target = "طاقة سحرية";
                    break;
                case 4:
                    // Generated glossary term violation
                    int badTerm = (i % 280) + 1;
                    source = $"Collect RelicOfDawn{badTerm} and Guild Rank {badTerm} today.";
                    target = $"اجمع الغنيمة واللقب اليوم.";
                    break;
                case 5:
                    // Generated glossary term satisfied
                    int okTerm = (i % 280) + 1;
                    source = $"Equipped Arcane Shard {okTerm} successfully.";
                    target = $"تم تجهيز شظيه سحر {okTerm} بنجاح.";
                    break;
                case 6:
                    // Taa marbuta / Alef maqsura normalization match
                    source = $"Visit the Library near the Hospital #{i}.";
                    target = $"قم بزيارة المكتبه قرب المستشفي #{i}.";
                    break;
                case 7:
                    // Ordinary dialogue with no glossary terms at all
                    source = $"The wind howls softly across the northern mountains at night ({i}).";
                    target = $"تعوي الرياح بهدوء عبر الجبال الشمالية ليلاً ({i}).";
                    break;
                case 8:
                    // Draft translated unit with single violation
                    source = $"Drink a Health Potion before battle {i}.";
                    target = $"اشرب دواءً قبل المعركة {i}.";
                    status = "translated";
                    break;
                default:
                    // Whitespace/trimmed glossary term satisfied
                    source = $"Rest inside the Sanctuary #{i}.";
                    target = $"استرح داخل الملاذ الآمن #{i}.";
                    break;
            }

            units.Add(new Unit
            {
                Id = $"u_{i:D4}",
                Path = "dialogue.json",
                Locator = $"/lines/{i:D4}",
                Source = source,
                Target = target,
                Status = status
            });
        }

        // Measure legacy per-unit sort+check baseline vs precompiled CheckUnit across all 5,000 units
        var legacyResults = new IReadOnlyList<GlossaryTermViolation>[units.Count];
        var swLegacy = Stopwatch.StartNew();
        for (int i = 0; i < units.Count; i++)
            legacyResults[i] = LegacyCheckUnitReference(units[i].Source, units[i].Target, manualGlossary, "unity");
        swLegacy.Stop();

        var compiledResults = new IReadOnlyList<GlossaryTermViolation>[units.Count];
        var swCompiled = Stopwatch.StartNew();
        for (int i = 0; i < units.Count; i++)
            compiledResults[i] = GlossaryConsistencyChecker.CheckUnit(units[i].Source, units[i].Target, compiled, "unity");
        swCompiled.Stop();

        output.WriteLine(
            $"Glossary 5,000 units x 300 terms — Legacy: {swLegacy.Elapsed.TotalMilliseconds:F2} ms | Compile: {swCompile.Elapsed.TotalMilliseconds:F2} ms + Compiled CheckUnit: {swCompiled.Elapsed.TotalMilliseconds:F2} ms");

        int totalViolations = 0;
        for (int i = 0; i < units.Count; i++)
        {
            Assert.Equal(legacyResults[i], compiledResults[i]);
            totalViolations += compiledResults[i].Count;
        }
        Assert.True(totalViolations >= 2_500);

        // Verify dictionary overload delegation & AuditProject end-to-end parity
        Assert.Equal(legacyResults[1], GlossaryConsistencyChecker.CheckUnit(units[1].Source, units[1].Target, manualGlossary, "unity"));

        using var ws = new TempWorkspace();
        using var store = ProjectStore.Create(ws.PathOf("audit-scale.locara"), "AuditScale");
        store.Set("scanned_engine", "unity");
        foreach (var (k, v) in manualGlossary)
            store.Glossary(k, v);

        var swAudit = Stopwatch.StartNew();
        var report = GlossaryConsistencyChecker.AuditProject(store, scope: units);
        swAudit.Stop();
        output.WriteLine($"Glossary AuditProject (5,000 units, 300 terms): {swAudit.Elapsed.TotalMilliseconds:F2} ms");

        Assert.Equal(5_000, report.ScannedUnits);
        Assert.Equal(300, report.ManualTermCount);
        Assert.Equal(totalViolations, report.TotalTermViolations);
    }

    [Fact]
    public void TargetLanguageSlotService_2000MultiLocalePaths_DiscoverAndResolveWithExactParityAndCacheInvalidation()
    {
        // Build exactly 2,000 paths across en/de/fr/ru/es + English-only DLC files + non-locale config files
        var allPaths = new List<string>(2_000);
        var activePaths = new List<string>(520);

        (string DirCode, string ShortCode, string BundleWord)[] locales =
        [
            ("en-US", "en", "english"),
            ("de-DE", "de", "german"),
            ("fr-FR", "fr", "french"),
            ("ru-RU", "ru", "russian"),
            ("es-ES", "es", "spanish")
        ];

        // 1. 200 directory-based JSON groups x 5 locales = 1,000 paths
        for (int i = 0; i < 200; i++)
        {
            foreach (var (dirCode, _, _) in locales)
            {
                string p = $"locales/{dirCode}/chapter_{i / 20:D2}/scene_{i:D3}.json";
                allPaths.Add(p);
                if (dirCode == "en-US")
                    activePaths.Add(p);
            }
        }

        // 2. 60 filename-based JSON groups x 5 locales = 300 paths
        for (int i = 0; i < 60; i++)
        {
            foreach (var (_, shortCode, _) in locales)
            {
                string p = $"localization/ui_strings_{i:D3}_{shortCode}.json";
                allPaths.Add(p);
                if (shortCode == "en")
                    activePaths.Add(p);
            }
        }

        // 3. 30 Godot container .translation groups x 5 locales = 150 paths
        for (int i = 0; i < 30; i++)
        {
            foreach (var (_, shortCode, _) in locales)
            {
                string p = $"game.pck | res://translations/bank_{i:D2}.{shortCode}.translation";
                allPaths.Add(p);
                if (shortCode == "en")
                    activePaths.Add(p);
            }
        }

        // 4. 30 Unity Addressables .bundle groups with distinct 8-hex hashes x 5 locales = 150 paths
        for (int i = 0; i < 30; i++)
        {
            for (int locIdx = 0; locIdx < locales.Length; locIdx++)
            {
                var (_, shortCode, word) = locales[locIdx];
                string hash = ((i + 1) * 0x104729 + (locIdx + 1) * 0x111111).ToString("x8", CultureInfo.InvariantCulture);
                string p = $"StreamingAssets/aa/loc-tables-{word}({shortCode})_assets_{i:D2}_{hash}.bundle";
                allPaths.Add(p);
                if (shortCode == "en")
                    activePaths.Add(p);
            }
        }

        // 5. 200 English-only DLC paths (no sibling files yet -> tests partial sibling folder adoption!)
        for (int i = 0; i < 200; i++)
        {
            string p = $"locales/en-US/dlc/quest_{i:D3}.json";
            allPaths.Add(p);
            activePaths.Add(p);
        }

        // 6. 200 non-locale engine/config paths -> total = 1000 + 300 + 150 + 150 + 200 + 200 = 2,000 paths!
        var nonLocaleProbePaths = new List<string>(20);
        for (int i = 0; i < 200; i++)
        {
            string p = $"engine/content/config/table_{i:D3}.json";
            allPaths.Add(p);
            if (i < 20)
                nonLocaleProbePaths.Add(p);
        }

        Assert.Equal(2_000, allPaths.Count);
        Assert.Equal(520, activePaths.Count);

        var swBuildIndex = Stopwatch.StartNew();
        var pathIndex = TargetLanguageSlotService.BuildPathIndex(allPaths);
        swBuildIndex.Stop();
        Assert.Equal(2_000, pathIndex.Count);

        var swDiscoverIndexed = Stopwatch.StartNew();
        var slotsFromIndex = TargetLanguageSlotService.DiscoverFromPaths(activePaths, pathIndex);
        swDiscoverIndexed.Stop();

        var swDiscoverList = Stopwatch.StartNew();
        var slotsFromList = TargetLanguageSlotService.DiscoverFromPaths(activePaths, allPaths);
        swDiscoverList.Stop();

        Assert.Equal(4, slotsFromIndex.Count);
        Assert.Equal(slotsFromIndex, slotsFromList);
        Assert.All(slotsFromIndex, slot =>
        {
            Assert.Equal(320, slot.MatchedResourceCount);
            Assert.Equal(520, slot.TotalActiveResourceCount);
        });
        Assert.Contains(slotsFromIndex, s => s.LocaleCode == "de-DE");
        Assert.Contains(slotsFromIndex, s => s.LocaleCode == "fr-FR");
        Assert.Contains(slotsFromIndex, s => s.LocaleCode == "ru-RU");
        Assert.Contains(slotsFromIndex, s => s.LocaleCode == "es-ES");

        // Repeated ResolveSiblingTargetPath calls across all 520 active + 20 non-locale paths x 6 target locales = 3,240 lookups
        string[] queryLocales = ["de-DE", "de", "fr", "ru", "es", "it-IT"];
        var probeSources = activePaths.Concat(nonLocaleProbePaths).ToList();

        var swResolveIndexed = Stopwatch.StartNew();
        var indexedOutcomes = new List<(string? Path, bool Exists)>(probeSources.Count * queryLocales.Length);
        foreach (string src in probeSources)
        {
            foreach (string loc in queryLocales)
            {
                string? resolved = TargetLanguageSlotService.ResolveSiblingTargetPath(src, loc, pathIndex, out bool exists);
                indexedOutcomes.Add((resolved, exists));
            }
        }
        swResolveIndexed.Stop();

        var swResolveWeakCached = Stopwatch.StartNew();
        var cachedListOutcomes = new List<(string? Path, bool Exists)>(probeSources.Count * queryLocales.Length);
        foreach (string src in probeSources)
        {
            foreach (string loc in queryLocales)
            {
                string? resolved = TargetLanguageSlotService.ResolveSiblingTargetPath(src, loc, allPaths, out bool exists);
                cachedListOutcomes.Add((resolved, exists));
            }
        }
        swResolveWeakCached.Stop();

        output.WriteLine(
            $"TargetLanguageSlot 2,000 paths — BuildPathIndex: {swBuildIndex.Elapsed.TotalMilliseconds:F2} ms | Discover(index): {swDiscoverIndexed.Elapsed.TotalMilliseconds:F2} ms | 3,240x Resolve(index): {swResolveIndexed.Elapsed.TotalMilliseconds:F2} ms | 3,240x Resolve(cached List): {swResolveWeakCached.Elapsed.TotalMilliseconds:F2} ms");

        Assert.Equal(indexedOutcomes, cachedListOutcomes);

        // Spot-check key resolution categories
        string? dirMatch = TargetLanguageSlotService.ResolveSiblingTargetPath("locales/en-US/chapter_00/scene_000.json", "de", pathIndex, out bool dirExists);
        Assert.True(dirExists);
        Assert.Equal("locales/de-DE/chapter_00/scene_000.json", dirMatch);

        string? fileMatch = TargetLanguageSlotService.ResolveSiblingTargetPath("localization/ui_strings_000_en.json", "fr-FR", pathIndex, out bool fileExists);
        Assert.True(fileExists);
        Assert.Equal("localization/ui_strings_000_fr.json", fileMatch);

        string? godotMatch = TargetLanguageSlotService.ResolveSiblingTargetPath("game.pck | res://translations/bank_00.en.translation", "ru-RU", pathIndex, out bool godotExists);
        Assert.True(godotExists);
        Assert.Equal("game.pck | res://translations/bank_00.ru.translation", godotMatch);

        string? bundleMatch = TargetLanguageSlotService.ResolveSiblingTargetPath(
            activePaths[290],
            "es-ES",
            pathIndex,
            out bool bundleExists);
        Assert.True(bundleExists);
        Assert.Contains("spanish(es)_assets_00_", bundleMatch, StringComparison.Ordinal);

        // Partial sibling folder adopts existing "de-DE" folder spelling with exists == false
        string? dlcDropIn = TargetLanguageSlotService.ResolveSiblingTargetPath("locales/en-US/dlc/quest_000.json", "de", allPaths, out bool dlcExistsBefore);
        Assert.False(dlcExistsBefore);
        Assert.Equal("locales/de-DE/dlc/quest_000.json", dlcDropIn);

        // Brand-new locale synthesizes direct drop-in path
        string? newLocaleDropIn = TargetLanguageSlotService.ResolveSiblingTargetPath("locales/en-US/dlc/quest_000.json", "it-IT", pathIndex, out bool itExists);
        Assert.False(itExists);
        Assert.Equal("locales/it-IT/dlc/quest_000.json", newLocaleDropIn);

        // Non-locale path returns null
        string? nonLocaleResolved = TargetLanguageSlotService.ResolveSiblingTargetPath("engine/content/config/table_000.json", "de-DE", pathIndex, out bool nonLocaleExists);
        Assert.False(nonLocaleExists);
        Assert.Null(nonLocaleResolved);

        // Mutating allPaths (Count: 2000 -> 2001) automatically invalidates ConditionalWeakTable entry!
        allPaths.Add("locales/de-DE/dlc/quest_000.json");
        string? dlcAfterAdd = TargetLanguageSlotService.ResolveSiblingTargetPath("locales/en-US/dlc/quest_000.json", "de", allPaths, out bool dlcExistsAfter);
        Assert.True(dlcExistsAfter);
        Assert.Equal("locales/de-DE/dlc/quest_000.json", dlcAfterAdd);
    }

    private static IReadOnlyList<GlossaryTermViolation> LegacyCheckUnitReference(
        string? source,
        string? target,
        IReadOnlyDictionary<string, string>? manualGlossary,
        string engine)
    {
        if (manualGlossary == null || manualGlossary.Count == 0
            || string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
            return [];

        string maskedSource = Tokens.Mask(source, engine).Text;
        string trimmedSource = source.Trim();
        string trimmedTarget = target.Trim();
        string normalizedTarget = GlossaryConsistencyChecker.NormalizeArabic(trimmedTarget);

        List<GlossaryTermViolation>? violations = null;
        foreach (var (rawKey, rawVal) in manualGlossary.OrderByDescending(kv => kv.Key.Length))
        {
            string termSource = (rawKey ?? "").Trim();
            string expectedArabic = (rawVal ?? "").Trim();
            if (termSource.Length == 0 || expectedArabic.Length == 0) continue;

            if (!LiveGlossary.ContainsWholeTerm(maskedSource, termSource))
                continue;

            if (GlossaryConsistencyChecker.ContainsExpectedArabic(trimmedTarget, normalizedTarget, expectedArabic))
                continue;

            bool isExact = string.Equals(trimmedSource, termSource, StringComparison.OrdinalIgnoreCase);
            violations ??= [];
            violations.Add(new GlossaryTermViolation(termSource, expectedArabic, isExact));
        }

        return violations ?? (IReadOnlyList<GlossaryTermViolation>)[];
    }
}

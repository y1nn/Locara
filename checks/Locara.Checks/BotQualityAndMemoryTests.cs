using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class BotQualityAndMemoryTests
{
    [Fact]
    public void ProjectSettingsPersistsWorldBriefPlayerAddressModeAndDescribesRules()
    {
        using var ws = new TempWorkspace();
        string projDir = ws.PathOf("settings-proj");

        using (var store = ProjectStore.Create(projDir, "BriefTest"))
        {
            var settings = new ProjectSettings(store);

            Assert.Equal("", settings.WorldBrief);
            Assert.Equal(PlayerAddressMode.MasculineDefault, settings.PlayerAddress);

            settings.WorldBrief = "  عالم خيال مظلم، إيلينا قائدة الحرس.  ";
            settings.PlayerAddress = PlayerAddressMode.Feminine;
            Assert.Equal("عالم خيال مظلم، إيلينا قائدة الحرس.", settings.WorldBrief);
            Assert.Equal(PlayerAddressMode.Feminine, settings.PlayerAddress);
            Assert.Equal("feminine", store.Get(ProjectSettings.PlayerAddressModeKey));
        }

        // Re-open from disk and verify persistence + all enum roundtrips
        using (var reopened = new ProjectStore(projDir))
        {
            var settings = new ProjectSettings(reopened);
            Assert.Equal("عالم خيال مظلم، إيلينا قائدة الحرس.", settings.WorldBrief);
            Assert.Equal(PlayerAddressMode.Feminine, settings.PlayerAddress);

            settings.PlayerAddress = PlayerAddressMode.Neutral;
            Assert.Equal(PlayerAddressMode.Neutral, settings.PlayerAddress);
            Assert.Equal("neutral", reopened.Get(ProjectSettings.PlayerAddressModeKey));

            settings.PlayerAddress = PlayerAddressMode.MasculineDefault;
            Assert.Equal(PlayerAddressMode.MasculineDefault, settings.PlayerAddress);
            Assert.Equal("masculine", reopened.Get(ProjectSettings.PlayerAddressModeKey));

            // Unknown raw values safely fall back to MasculineDefault
            reopened.Set(ProjectSettings.PlayerAddressModeKey, "unexpected_value");
            Assert.Equal(PlayerAddressMode.MasculineDefault, settings.PlayerAddress);
        }

        string mascRule = ProjectSettings.DescribePlayerAddressRule(PlayerAddressMode.MasculineDefault);
        string femRule = ProjectSettings.DescribePlayerAddressRule(PlayerAddressMode.Feminine);
        string neutRule = ProjectSettings.DescribePlayerAddressRule(PlayerAddressMode.Neutral);

        Assert.Contains("المفرد المذكر (أنتَ)", mascRule);
        Assert.Contains("صيغة المصدر", mascRule);
        Assert.Contains("المفرد المؤنث (أنتِ)", femRule);
        Assert.Contains("صيغة المصدر", femRule);
        Assert.Contains("الصياغات المحايدة", neutRule);
        Assert.Contains("صيغة المصدر", neutRule);
    }

    [Fact]
    public void ContextLineRemainsBackwardCompatibleWithOptionalSpeakerSerialization()
    {
        var legacy = new ContextLine("Hello", "مرحباً");
        Assert.Null(legacy.Speaker);
        string legacyJson = JsonSerializer.Serialize(legacy);
        Assert.DoesNotContain("Speaker", legacyJson, StringComparison.OrdinalIgnoreCase);

        var deserializedLegacy = JsonSerializer.Deserialize<ContextLine>("""{"Source":"Save","Target":"حفظ"}""");
        Assert.NotNull(deserializedLegacy);
        Assert.Equal("Save", deserializedLegacy!.Source);
        Assert.Equal("حفظ", deserializedLegacy.Target);
        Assert.Null(deserializedLegacy.Speaker);

        var spoken = new ContextLine("Follow me.", "اتبعني.", "Elena");
        string spokenJson = JsonSerializer.Serialize(spoken);
        Assert.Contains("Elena", spokenJson, StringComparison.Ordinal);
        var roundTrip = JsonSerializer.Deserialize<ContextLine>(spokenJson);
        Assert.Equal("Elena", roundTrip!.Speaker);
    }

    [Fact]
    public void GameTermMinerTryExtractSpeakerHandlesFormatsIgnoresNoiseAndMinesSpeakers()
    {
        // Colon prefix in source
        Assert.True(GameTermMiner.TryExtractSpeaker("Elena: Hold the gate!", "", out string sp1));
        Assert.Equal("Elena", sp1);

        // Context speaker= and [Speaker]
        Assert.True(GameTermMiner.TryExtractSpeaker("Ready?", "speaker=Aldric", out string sp2));
        Assert.Equal("Aldric", sp2);
        Assert.True(GameTermMiner.TryExtractSpeaker("Ready?", "[Vance]", out string sp3));
        Assert.Equal("Vance", sp3);

        // Ren'Py quoted and bare character tags
        Assert.True(GameTermMiner.TryExtractSpeaker("Stay sharp.", "\"Captain Vance\"", out string sp4));
        Assert.Equal("Captain Vance", sp4);
        Assert.True(GameTermMiner.TryExtractSpeaker("Good morning!", "sylvie", out string sp5));
        Assert.Equal("sylvie", sp5);
        Assert.True(GameTermMiner.TryExtractSpeaker("Over here.", "aldric", out string sp6));
        Assert.Equal("aldric", sp6);

        // Dialogue key prefixes
        Assert.True(GameTermMiner.TryExtractSpeaker("Move out.", "dlg_elena_01", out string sp7));
        Assert.Equal("elena", sp7);
        Assert.True(GameTermMiner.TryExtractSpeaker("Watch the flank.", "vo_aldric_intro", out string sp8));
        Assert.Equal("aldric", sp8);
        Assert.True(GameTermMiner.TryExtractSpeaker("Let's go.", "char_sylvie_greet", out string sp9));
        Assert.Equal("sylvie", sp9);

        // Must ignore structural noise, locators, row indices, lowercase bracket tags, and stopwords
        Assert.False(GameTermMiner.TryExtractSpeaker("Save", "row 15", out _));
        Assert.False(GameTermMiner.TryExtractSpeaker("Potion", "/items/0/name", out _));
        Assert.False(GameTermMiner.TryExtractSpeaker("Settings", "key:ui.settings", out _));
        Assert.False(GameTermMiner.TryExtractSpeaker("Welcome", "Event /events/14/pages/0/list/28", out _));
        Assert.False(GameTermMiner.TryExtractSpeaker("Potion", "[item]", out _));
        Assert.False(GameTermMiner.TryExtractSpeaker("Play", "Options", out _));
        Assert.False(GameTermMiner.TryExtractSpeaker("Note: press E to interact.", "", out _));

        // ExtractRecurringTerms mines Ren'Py and dialogue-key speakers with IsSpeaker = true
        var batches = new[]
        {
            new TeamBatch(1, "ch1.rpy",
            [
                new TeamRow("1", 1, "We leave at dawn.", "sylvie"),
                new TeamRow("2", 1, "Bring enough rations.", "sylvie"),
                new TeamRow("3", 1, "Stand your ground!", "\"Captain Vance\""),
                new TeamRow("4", 1, "Watch the eastern wall.", "\"Captain Vance\""),
                new TeamRow("5", 1, "Follow my lead.", "dlg_aldric_01"),
                new TeamRow("6", 1, "Stay close.", "vo_aldric_02"),
                new TeamRow("7", 1, "Save", "row 15"),
                new TeamRow("8", 1, "Load", "row 16")
            ])
        };

        var mined = GameTermMiner.ExtractRecurringTerms(batches, maxTerms: 20);
        Assert.Contains(mined, t => t.Term.Equals("sylvie", StringComparison.OrdinalIgnoreCase) && t.IsSpeaker);
        Assert.Contains(mined, t => t.Term.Equals("Captain Vance", StringComparison.OrdinalIgnoreCase) && t.IsSpeaker);
        Assert.Contains(mined, t => t.Term.Equals("aldric", StringComparison.OrdinalIgnoreCase) && t.IsSpeaker);
        Assert.DoesNotContain(mined, t => t.Term.Contains("row", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SmartQaEvaluatorAvoidsPlaceholderFalsePositivesRoutesPronounsAndNormalizesArabicStems()
    {
        // Verified placeholders & markup tags must NOT falsely trigger Latin QA check
        Assert.False(SmartQaEvaluator.NeedsReview(new TeamRow("1", 1, "Save {slot}", ""), "حفظ {slot}", null));
        Assert.False(SmartQaEvaluator.NeedsReview(new TeamRow("2", 1, "<color=#fff>Start</color>", ""), "<color=#fff>ابدأ</color>", null));

        // Short lines with English personal/address pronouns or apostrophes route to QA
        Assert.True(SmartQaEvaluator.NeedsReview(new TeamRow("3", 1, "You were right", ""), "كنت محقًا", null));
        Assert.True(SmartQaEvaluator.NeedsReview(new TeamRow("4", 1, "She knows", ""), "إنها تعرف", null));
        Assert.True(SmartQaEvaluator.NeedsReview(new TeamRow("5", 1, "We win", ""), "لقد فزنا", null));
        Assert.True(SmartQaEvaluator.NeedsReview(new TeamRow("6", 1, "Don't stop", ""), "لا تتوقف", null));

        // Short dialogue lines (by context/engine) route to QA
        Assert.True(SmartQaEvaluator.NeedsReview(new TeamRow("dlg_01", 1, "Run now", "speaker=Elena"), "اركض الآن", null));
        Assert.True(SmartQaEvaluator.NeedsReview(new TeamRow("b1", 1, "Run now", "sylvie"), "اركض الآن", null, engine: "renpy"));

        // Arabic glossary normalization: hamza (أ/إ/آ -> ا), tashkeel/tatweel, ة -> ه, ى -> ي
        var glossary = new Dictionary<string, string>
        {
            ["Elena"] = "إيلينا",
            ["Crimson Citadel"] = "القلعة القرمزية",
            ["Musa"] = "موسى"
        };
        Assert.False(SmartQaEvaluator.NeedsReview(new TeamRow("7", 1, "Gift Elena", ""), "هدية لايلينا", glossary));
        Assert.False(SmartQaEvaluator.NeedsReview(new TeamRow("8", 1, "Gift Elena", ""), "هديّة لإيلِينـا", glossary));
        Assert.False(SmartQaEvaluator.NeedsReview(new TeamRow("9", 1, "Crimson Citadel Map", ""), "خريطة القلعه القرمزيه", glossary));
        Assert.False(SmartQaEvaluator.NeedsReview(new TeamRow("10", 1, "Musa Seal", ""), "ختم موسي", glossary));

        // BotQualityGuard integration inside SmartQaEvaluator
        Assert.True(SmartQaEvaluator.NeedsReview(new TeamRow("11", 1, "Play", ""), "مسرحية", null));
        Assert.True(SmartQaEvaluator.NeedsReview(new TeamRow("12", 1, "Save", ""), "__LOCARA_0__ حفظ", null));
    }

    [Fact]
    public void BotQualityGuardDetectsMasksNewlinesUntranslatedTextAndUiHomographs()
    {
        // 1. Leaked mask token
        Assert.NotEmpty(BotQualityGuard.CheckDraft("Save {0}", "حفظ __LOCARA_0__"));

        // 2. Unexpected line break
        Assert.NotEmpty(BotQualityGuard.CheckDraft("New Game", "لعبة\nجديدة"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Line 1\nLine 2", "السطر 1\nالسطر 2"));

        // 3. Untranslated foreign prose vs allowed technical acronyms / codes / URLs / keybindings
        Assert.NotEmpty(BotQualityGuard.CheckDraft("Press Start", "Press Start"));
        Assert.NotEmpty(BotQualityGuard.CheckDraft("SAVE", "SAVE"));
        Assert.Equal("", BotQualityGuard.CheckDraft("FPS", "FPS"));
        Assert.Equal("", BotQualityGuard.CheckDraft("DX12", "DX12"));
        Assert.Equal("", BotQualityGuard.CheckDraft("v1.2", "v1.2"));
        Assert.Equal("", BotQualityGuard.CheckDraft("https://example.com/docs", "https://example.com/docs"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Ctrl+Shift+S", "Ctrl+Shift+S"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Save {slot}", "حفظ {slot}"));

        // 4. Game UI false-sense homograph guard
        Assert.NotEmpty(BotQualityGuard.CheckDraft("Play", "مسرحية"));
        Assert.NotEmpty(BotQualityGuard.CheckDraft("Play", "يعزف"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Play", "لعب"));

        Assert.NotEmpty(BotQualityGuard.CheckDraft("Resume", "سيرة ذاتية"));
        Assert.NotEmpty(BotQualityGuard.CheckDraft("Resume", "سيرة"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Resume", "استئناف"));

        Assert.NotEmpty(BotQualityGuard.CheckDraft("Back", "ظهر"));
        Assert.NotEmpty(BotQualityGuard.CheckDraft("Back", "الظهر"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Back", "رجوع"));

        Assert.NotEmpty(BotQualityGuard.CheckDraft("Chest", "صدر"));
        Assert.NotEmpty(BotQualityGuard.CheckDraft("Chest", "الصدر"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Chest", "صندوق"));

        Assert.NotEmpty(BotQualityGuard.CheckDraft("Save", "إنقاذ"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Save", "حفظ"));
        // Narrative dialogue context exempts "Save" -> "إنقاذ"
        Assert.Equal("", BotQualityGuard.CheckDraft("Save", "إنقاذ", context: "dialogue_elena"));

        Assert.NotEmpty(BotQualityGuard.CheckDraft("Exit", "استقالة"));
        Assert.NotEmpty(BotQualityGuard.CheckDraft("Quit", "استقالة"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Quit", "خروج"));

        Assert.NotEmpty(BotQualityGuard.CheckDraft("Credits", "قروض"));
        Assert.NotEmpty(BotQualityGuard.CheckDraft("Credits", "ائتمان"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Credits", "فريق العمل"));
    }

    [Fact]
    public void LiveGlossaryFiltersStopwordsAndSentencesMatchesPluralsOrdersDeterministicallyAndTracksConflicts()
    {
        var manual = new Dictionary<string, string>
        {
            ["Citadel"] = "القلعة",
            ["Crimson Citadel Gate"] = "بوابة القلعة القرمزية"
        };
        var initialBot = new Dictionary<string, string>
        {
            ["Soul Vessel"] = "وعاء الروح",
            ["Spy"] = "جاسوس",
            ["Boss"] = "زعيم",
            ["Elena"] = "إيلينا"
        };

        var live = new LiveGlossary(manual, initialBot);

        // Rejects stopwords, "The " + stopword, and full sentences (>5 words or sentence punctuation)
        var rejected = live.TryAddBotTerms(new Dictionary<string, string>
        {
            ["Options"] = "خيارات",
            ["The Game"] = "اللعبة",
            ["Where is the hidden key?"] = "أين المفتاح المخفي؟",
            ["Enter the gate."] = "ادخل البوابة.",
            ["Watch out!"] = "انتبه!",
            ["Line one\nLine two"] = "سطر أول",
            ["One Two Three Four Five Six"] = "ست كلمات طويلة",
            ["Shadow Guild"] = "نقابة الظل"
        }, overwrite: false, isAuthoritative: false);

        Assert.Single(rejected);
        Assert.True(rejected.ContainsKey("Shadow Guild"));

        // Plural and possessive matching
        var matchedPlurals = live.MatchForTexts(
        [
            "Elena’s Soul Vessels were stolen by Spies and Bosses near the Crimson Citadel Gate."
        ]);
        Assert.Equal("وعاء الروح", matchedPlurals["Soul Vessel"]);
        Assert.Equal("جاسوس", matchedPlurals["Spy"]);
        Assert.Equal("زعيم", matchedPlurals["Boss"]);
        Assert.Equal("إيلينا", matchedPlurals["Elena"]);
        Assert.Equal("بوابة القلعة القرمزية", matchedPlurals["Crimson Citadel Gate"]);

        // Also check ASCII apostrophe possessive
        Assert.True(LiveGlossary.ContainsWholeTerm("Elena's blade", "Elena"));
        Assert.True(LiveGlossary.ContainsWholeTerm("The Soul Vessels glow.", "Soul Vessel"));
        Assert.True(LiveGlossary.ContainsWholeTerm("Two Spies escaped.", "Spy"));
        Assert.False(LiveGlossary.ContainsWholeTerm("Spiesing", "Spy"));

        // Deterministic ordering: manual (longest first) -> authoritative bot (longest first) -> non-authoritative bot (longest first)
        live.TryAddBotTerms(new Dictionary<string, string>
        {
            ["Runic Blade"] = "النصل الروني",
            ["Orb"] = "كرة"
        }, overwrite: false, isAuthoritative: false);

        var ordered = live.MatchForTexts(
            ["Crimson Citadel Gate Citadel Soul Vessel Elena Runic Blade Orb"],
            maxMatches: 5);
        Assert.Equal(
            ["Crimson Citadel Gate", "Citadel", "Soul Vessel", "Elena", "Runic Blade"],
            ordered.Keys.ToArray());

        // Conflict tracking when overwrite: false rejects a conflicting Arabic target
        var conflictAttempt = live.TryAddBotTerms(new Dictionary<string, string>
        {
            ["Runic Blade"] = "سيف الرون",
            ["Soul Vessel"] = "إناء الروح"
        }, overwrite: false, isAuthoritative: false);
        Assert.Empty(conflictAttempt);

        var conflicts = live.GetConflicts();
        Assert.True(conflicts.ContainsKey("Runic Blade"));
        Assert.Contains("النصل الروني", conflicts["Runic Blade"]);
        Assert.Contains("سيف الرون", conflicts["Runic Blade"]);
        Assert.True(conflicts.ContainsKey("Soul Vessel"));
        Assert.Contains("وعاء الروح", conflicts["Soul Vessel"]);
        Assert.Contains("إناء الروح", conflicts["Soul Vessel"]);
    }

    [Fact]
    public void LiveTranslationMemoryNormalizesSemanticScopesCompactsContextAndSeedsSafelyFromStore()
    {
        // Semantic scope strips volatile row/array indices while isolating UI vs lore vs speaker dialogue
        string uiScopeA = LiveTranslationMemory.NormalizeSemanticScope("ui/menu.json", "/buttons/0/label", "row 12", "");
        string uiScopeB = LiveTranslationMemory.NormalizeSemanticScope("ui/pause.json", "/buttons/9/label", "row 412", "");
        Assert.Equal("ui|", uiScopeA);
        Assert.Equal(uiScopeA, uiScopeB);

        string loreScopeA = LiveTranslationMemory.NormalizeSemanticScope("data/items.json", "/items/0/name", "row 1", "");
        string loreScopeB = LiveTranslationMemory.NormalizeSemanticScope("data/items.json", "/items/42/name", "row 43", "");
        Assert.Equal("lore|", loreScopeA);
        Assert.Equal(loreScopeA, loreScopeB);

        string elenaScopeA = LiveTranslationMemory.NormalizeSemanticScope("dialogue/ch1.json", "/0/text", "speaker=Elena", "");
        string elenaScopeB = LiveTranslationMemory.NormalizeSemanticScope("dialogue/ch2.json", "/99/text", "speaker=Elena", "");
        string aldricScope = LiveTranslationMemory.NormalizeSemanticScope("dialogue/ch1.json", "/1/text", "speaker=Aldric", "");
        Assert.Equal("dlg|elena", elenaScopeA);
        Assert.Equal(elenaScopeA, elenaScopeB);
        Assert.Equal("dlg|aldric", aldricScope);
        Assert.NotEqual(uiScopeA, elenaScopeA);
        Assert.NotEqual(elenaScopeA, aldricScope);

        string rpgScopeA = LiveTranslationMemory.NormalizeSemanticScope("data/Map001.json", "/events/14/pages/0/list/28/parameters/0", "Event /events/14/pages/0/list/28", "rpgmaker");
        string rpgScopeB = LiveTranslationMemory.NormalizeSemanticScope("data/Map002.json", "/events/3/pages/1/list/4/parameters/0", "Event /events/3/pages/1/list/4", "rpgmaker");
        Assert.Equal("dlg|", rpgScopeA);
        Assert.Equal(rpgScopeA, rpgScopeB);

        // CompactPromptContext
        Assert.Equal("", LiveTranslationMemory.CompactPromptContext("row 412"));
        Assert.Equal("", LiveTranslationMemory.CompactPromptContext("  Row 7  "));
        Assert.Equal("Event 14", LiveTranslationMemory.CompactPromptContext("Event /events/14/pages/0/list/28"));
        Assert.Equal("speaker=Elena", LiveTranslationMemory.CompactPromptContext("speaker=Elena"));
        Assert.Equal("MainMenu/PlayButton", LiveTranslationMemory.CompactPromptContext("MainMenu/PlayButton"));

        // SeedFromStore prioritizes approved over translated and filters out broken/defective entries
        using var ws = new TempWorkspace();
        string projDir = ws.PathOf("tm-proj");
        using var store = ProjectStore.Create(projDir, "TmProject");
        store.Execute("""
            INSERT INTO units(id,path,locator,source,target,context,status,warning,active,revision,imported) VALUES
            ('u1','ui/menu.json','/0/btn','Continue','متابعة مسودة','row 1','translated','',1,1,''),
            ('u2','ui/pause.json','/1/btn','Continue','استمرار معتمد','row 9','approved','',1,1,''),
            ('u3','ui/menu.json','/2/btn','Options','خيارات','row 2','translated','',1,1,''),
            ('u4','ui/menu.json','/3/btn','Load {0}','تحميل بدون رمز','row 3','translated','',1,1,''),
            ('u5','ui/menu.json','/4/btn','Play','مسرحية','row 4','translated','',1,1,''),
            ('u6','ui/menu.json','/5/btn','Audio','الصوت','row 5','translated','تحذير قديم',1,1,''),
            ('u7','dialogue/ch1.json','/0/line','Continue','واصل الحديث','speaker=Elena','approved','',1,1,'');
            """);

        var memory = new LiveTranslationMemory();
        memory.SeedFromStore(store, engine: "");

        // Approved wins over translated for same semantic scope, even with different row index
        Assert.True(memory.TryGet("ui/other.json", "/99/btn", "Continue", "row 888", "", out string contUi));
        Assert.Equal("استمرار معتمد", contUi);

        // Clean translated UI entry is loaded
        Assert.True(memory.TryGet("ui/other.json", "/99/opt", "Options", "row 999", "", out string optUi));
        Assert.Equal("خيارات", optUi);

        // Speaker dialogue scope stays isolated from UI scope for identical source "Continue"
        Assert.True(memory.TryGet("dialogue/ch5.json", "/7/line", "Continue", "speaker=Elena", "", out string contElena));
        Assert.Equal("واصل الحديث", contElena);
        Assert.False(memory.TryGet("dialogue/ch5.json", "/7/line", "Continue", "speaker=Aldric", "", out _));

        // Broken token (u4), BotQualityGuard UI homograph (u5), and warned unit (u6) are skipped
        Assert.False(memory.TryGet("ui/menu.json", "/9/btn", "Load {0}", "row 9", "", out _));
        Assert.False(memory.TryGet("ui/menu.json", "/9/btn", "Play", "row 9", "", out _));
        Assert.False(memory.TryGet("ui/menu.json", "/9/btn", "Audio", "row 9", "", out _));

        // Thread safety under parallel Record / TryGet
        Parallel.For(0, 100, i =>
        {
            memory.Record("ui/menu.json", $"/btn/{i}", $"Item {i}", $"row {i}", $"عنصر {i}", "", authoritative: i % 2 == 0);
            Assert.True(memory.TryGet("ui/menu.json", $"/other/{i}", $"Item {i}", $"row {i + 100}", "", out string found));
            Assert.Equal($"عنصر {i}", found);
        });
    }

    [Fact]
    public void ReviewFixesPreventFalsePositivesOnBrokenPluralsEquipmentTechnicalTermsAndSpeakerlessDialogue()
    {
        // Finding 1: GlossaryConsistencyChecker allows Arabic broken plurals on English pluralized terms & aligns ة->ت
        var manual = new Dictionary<string, string>
        {
            ["Spy"] = "جاسوس",
            ["Boss"] = "زعيم",
            ["Soul Vessel"] = "وعاء الروح",
            ["Citadel"] = "القلعة"
        };
        var compiled = GlossaryConsistencyChecker.Compile(manual);
        Assert.Empty(GlossaryConsistencyChecker.CheckUnit("Two Spies appeared.", "ظهر جاسوسان وجواسيس.", compiled));
        Assert.Empty(GlossaryConsistencyChecker.CheckUnit("Defeat the Bosses.", "اهزم الزعماء.", compiled));
        Assert.Empty(GlossaryConsistencyChecker.CheckUnit("Collect Soul Vessels.", "اجمع أوعية الروح.", compiled));
        Assert.Empty(GlossaryConsistencyChecker.CheckUnit("The Citadel stands.", "تقف قلعتان عظيمتان.", compiled));
        Assert.Single(GlossaryConsistencyChecker.CheckUnit("Defeat the Boss.", "اهزم القائد.", compiled));

        // Finding 2: BotQualityGuard avoids false positives on quests, RPG slots, stage/music labels, and technical strings
        Assert.Equal("", BotQualityGuard.CheckDraft("Save the Hostages", "إنقاذ الرهائن", path: "data/quests.json"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Save Elena", "إنقاذ إيلينا", path: "data/objectives.json"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Save him.", "أنقذه.", path: "dialogue/npc.json"));
        Assert.NotEmpty(BotQualityGuard.CheckDraft("Save Game", "إنقاذ اللعبة", path: "ui/menu.json"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Chest", "الصدر", path: "data/armor_slots.json", locator: "/equipment/chest"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Back", "الظهر", path: "data/equipment.json", locator: "/gear/back"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Play Flute", "يعزف الناي"));
        Assert.Equal("", BotQualityGuard.CheckDraft("Stage Play", "مسرحية"));
        foreach (string tech in new[] { "60 Hz", "100 ms", "MSAA 4x", "Ctrl + C", "Vulkan", "OpenGL", "Steam", "Discord", "sRGB", "V-Sync" })
            Assert.Equal("", BotQualityGuard.CheckDraft(tech, tech));

        // Finding 5 & 10: Locator speaker extraction, speakerless dialogue isolation, and SmartQaEvaluator path/locator usage
        Assert.Equal("dlg|elena", LiveTranslationMemory.NormalizeSemanticScope("dialogue/ch1.json", "/dlg_elena_01", "row 1", ""));
        Assert.Equal("dlg|aldric", LiveTranslationMemory.NormalizeSemanticScope("dialogue/ch1.json", "/dlg_aldric_05", "row 2", ""));
        Assert.False(LiveTranslationMemory.CanReuseScope("dlg|"));
        var mem = new LiveTranslationMemory();
        mem.Record("dialogue/ch1.json", "/0/text", "I'm ready.", "row 1", "أنا مستعدة.", "");
        Assert.False(mem.TryGet("dialogue/ch2.json", "/5/text", "I'm ready.", "row 5", "", out _));

        var dialogueByPath = new TeamRow("h12345", 1, "Run now", "") { Path = "dialogue/ch1.json", Locator = "/line_01" };
        Assert.True(SmartQaEvaluator.NeedsReview(dialogueByPath, "اركض الآن", null));
        var dialogueByLocator = new TeamRow("h12346", 1, "Run now", "") { Path = "strings.json", Locator = "/dlg_elena_01" };
        Assert.True(SmartQaEvaluator.NeedsReview(dialogueByLocator, "اركض الآن", null));
    }
}

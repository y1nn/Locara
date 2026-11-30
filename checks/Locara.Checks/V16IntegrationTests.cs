using System.IO.Compression;
using System.Text;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class V16IntegrationTests
{
    [Fact]
    public void SelectiveDialogueAndTargetLanguageSlotEndToEndInstallAndRestore()
    {
        using var ws = new TempWorkspace();
        string gameDir = ws.PathOf("game");
        string enDialoguePath = Path.Combine(gameDir, "locales", "en-US", "dialogue.json");
        string enSettingsPath = Path.Combine(gameDir, "locales", "en-US", "settings.json");
        string deDialoguePath = Path.Combine(gameDir, "locales", "de-DE", "dialogue.json");
        string deSettingsPath = Path.Combine(gameDir, "locales", "de-DE", "settings.json");

        Directory.CreateDirectory(Path.GetDirectoryName(enDialoguePath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(deDialoguePath)!);

        const string enDialogueJson = """
            {
              "hero_intro": "I can't believe we made it out alive!",
              "elder_reply": "You must hurry before night falls."
            }
            """;
        const string enSettingsJson = """
            {
              "audio_volume": "Master Volume",
              "video_fullscreen": "Fullscreen"
            }
            """;
        const string deDialogueJson = """
            {
              "hero_intro": "Ich kann nicht glauben, dass wir es lebend geschafft haben!",
              "elder_reply": "Du musst dich beeilen, bevor die Nacht hereinbricht."
            }
            """;
        const string deSettingsJson = """
            {
              "audio_volume": "Gesamtlautstärke",
              "video_fullscreen": "Vollbild"
            }
            """;

        File.WriteAllText(enDialoguePath, enDialogueJson, new UTF8Encoding(false));
        File.WriteAllText(enSettingsPath, enSettingsJson, new UTF8Encoding(false));
        File.WriteAllText(deDialoguePath, deDialogueJson, new UTF8Encoding(false));
        File.WriteAllText(deSettingsPath, deSettingsJson, new UTF8Encoding(false));

        byte[] origEnDialogueBytes = File.ReadAllBytes(enDialoguePath);
        byte[] origEnSettingsBytes = File.ReadAllBytes(enSettingsPath);
        byte[] origDeDialogueBytes = File.ReadAllBytes(deDialoguePath);
        byte[] origDeSettingsBytes = File.ReadAllBytes(deSettingsPath);
        string origDeDialogueSha = PackageInstaller.FileHash(deDialoguePath);
        string origDeSettingsSha = PackageInstaller.FileHash(deSettingsPath);

        using var store = ProjectStore.Create(ws.PathOf("proj.locara"), "V16E2E", gameDir);
        var service = new ProjectService(store);
        var scan = service.Scan();
        Assert.Equal(4, scan.Units);
        Assert.All(store.Units(limit: -1), u => Assert.Contains("en-US", u.Path, StringComparison.OrdinalIgnoreCase));

        // 1. DiscoverTargetLanguageSlots finds de-DE alongside the default original slot
        var slots = service.DiscoverTargetLanguageSlots();
        Assert.Equal(2, slots.Count);
        Assert.True(slots[0].IsDefault);
        Assert.Equal("de-DE", slots[1].LocaleCode);
        Assert.Equal(2, slots[1].MatchedResourceCount);

        // 2. Restrict categories to DialogueAndSubtitles -> QA Gate counts only dialogue as untranslated
        var settings = new ProjectSettings(store);
        settings.SelectedContentCategories = ContentCategory.DialogueAndSubtitles;

        var qaBefore = PreBuildQaGate.Evaluate(store);
        Assert.Equal(QaReadinessLevel.WarningsOnly, qaBefore.Level);
        Assert.Equal(2, qaBefore.UntranslatedUnits.Count);
        Assert.Equal(2, qaBefore.ExcludedCategoryUnits);
        Assert.Contains("استثناء", qaBefore.UntranslatedUnits.Summary, StringComparison.Ordinal);

        // 3. Translate & approve ONLY the dialogue units
        var allUnits = store.Units(limit: -1);
        var dialogueUnits = ContentCategoryClassifier.Filter(allUnits, ContentCategory.DialogueAndSubtitles);
        Assert.Equal(2, dialogueUnits.Count);
        foreach (var unit in dialogueUnits)
        {
            unit.Target = unit.Source.Contains("alive", StringComparison.OrdinalIgnoreCase)
                ? "لا أصدق أننا نجونا!"
                : "عليك الإسراع قبل حلول الظلام.";
        }
        store.SavePage(dialogueUnits.Select(u => (u, Approve: true)).ToList());

        var qaAfter = PreBuildQaGate.Evaluate(store);
        Assert.Equal(QaReadinessLevel.Ready, qaAfter.Level);
        Assert.Equal(0, qaAfter.UntranslatedUnits.Count);
        Assert.Equal(2, qaAfter.ExcludedCategoryUnits);
        Assert.Contains("استثناء", qaAfter.UntranslatedUnits.Summary, StringComparison.Ordinal);

        // 4. Select de-DE target language slot, build, and install in-place
        settings.TargetLanguageSlot = "de-DE";
        var plan = service.Preview(final: true);
        Assert.Equal(2, plan.ChangedFiles.Count);
        Assert.Contains("locales/de-DE/dialogue.json", plan.ChangedFiles);
        Assert.Contains("locales/de-DE/settings.json", plan.ChangedFiles);
        Assert.DoesNotContain(plan.ChangedFiles, p => p.Contains("en-US", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("الألمانية", plan.Notice, StringComparison.Ordinal);

        string buildDir = ws.PathOf("build-out");
        var build = service.Build(buildDir, final: true, reviewed: plan);
        Assert.Equal(2, build.Translations);

        var install = PackageInstaller.InstallInPlace(store, build.Directory);
        Assert.Equal(2, install.Files);

        // 5. Verify English source files are 100% byte-for-byte untouched
        Assert.Equal(origEnDialogueBytes, File.ReadAllBytes(enDialoguePath));
        Assert.Equal(origEnSettingsBytes, File.ReadAllBytes(enSettingsPath));

        // 6. Verify German dialogue has Arabic translations
        string installedDeDialogue = File.ReadAllText(deDialoguePath, Encoding.UTF8);
        Assert.Contains("لا أصدق أننا نجونا!", installedDeDialogue, StringComparison.Ordinal);
        Assert.Contains("عليك الإسراع قبل حلول الظلام.", installedDeDialogue, StringComparison.Ordinal);
        Assert.DoesNotContain("Ich kann nicht glauben", installedDeDialogue, StringComparison.Ordinal);

        // 7. Verify German settings has clean English fallback (zero German text remaining!)
        string installedDeSettings = File.ReadAllText(deSettingsPath, Encoding.UTF8);
        Assert.Contains("Master Volume", installedDeSettings, StringComparison.Ordinal);
        Assert.Contains("Fullscreen", installedDeSettings, StringComparison.Ordinal);
        Assert.DoesNotContain("Gesamtlautstärke", installedDeSettings, StringComparison.Ordinal);
        Assert.DoesNotContain("Vollbild", installedDeSettings, StringComparison.Ordinal);

        // 8. Restore in-place and verify original German files restored byte-for-byte with SHA-256
        int restored = PackageInstaller.RestoreInPlace(store);
        Assert.Equal(2, restored);
        Assert.Equal(origDeDialogueBytes, File.ReadAllBytes(deDialoguePath));
        Assert.Equal(origDeSettingsBytes, File.ReadAllBytes(deSettingsPath));
        Assert.Equal(origDeDialogueSha, PackageInstaller.FileHash(deDialoguePath));
        Assert.Equal(origDeSettingsSha, PackageInstaller.FileHash(deSettingsPath));
        Assert.Equal(origEnDialogueBytes, File.ReadAllBytes(enDialoguePath));
        Assert.Equal(origEnSettingsBytes, File.ReadAllBytes(enSettingsPath));
    }

    [Fact]
    public void PreBuildQaGateRespectsAllVsSelectiveContentCategories()
    {
        using var ws = new TempWorkspace();
        string gameDir = ws.PathOf("game");
        Directory.CreateDirectory(Path.Combine(gameDir, "locales", "en"));
        File.WriteAllText(Path.Combine(gameDir, "locales", "en", "dialogue.json"), """
            { "dlg_1": "Are you ready for the journey ahead?" }
            """);
        File.WriteAllText(Path.Combine(gameDir, "locales", "en", "menu.json"), """
            { "menu_play_label": "Play Game", "menu_volume_label": "Master Volume" }
            """);
        File.WriteAllText(Path.Combine(gameDir, "locales", "en", "quests.json"), """
            { "quest_01_desc": "Defeat the guardian of the northern tower." }
            """);

        using var store = ProjectStore.Create(ws.PathOf("proj.locara"), "QaCats", gameDir);
        new ProjectService(store).Scan();
        var settings = new ProjectSettings(store);

        // Default = ContentCategory.All
        var qaAll = PreBuildQaGate.Evaluate(store);
        Assert.Equal(4, qaAll.TotalActiveUnits);
        Assert.Equal(4, qaAll.UntranslatedUnits.Count);
        Assert.Equal(0, qaAll.ExcludedCategoryUnits);

        // Selective: Dialogue + Lore only (excludes the 2 UI menu items)
        settings.SelectedContentCategories = ContentCategory.DialogueAndSubtitles | ContentCategory.LoreQuestsAndItems;
        var qaSelective = PreBuildQaGate.Evaluate(store);
        Assert.Equal(2, qaSelective.UntranslatedUnits.Count);
        Assert.Equal(2, qaSelective.ExcludedCategoryUnits);

        // Approve only the selected categories -> Ready
        var selectedUnits = ContentCategoryClassifier.Filter(store.Units(limit: -1), settings.SelectedContentCategories);
        Assert.Equal(2, selectedUnits.Count);
        foreach (var u in selectedUnits)
            u.Target = "ترجمة عربية معتمدة";
        store.SavePage(selectedUnits.Select(u => (u, Approve: true)).ToList());

        var qaSelectiveReady = PreBuildQaGate.Evaluate(store);
        Assert.Equal(QaReadinessLevel.Ready, qaSelectiveReady.Level);
        Assert.Equal(0, qaSelectiveReady.UntranslatedUnits.Count);
        Assert.Equal(2, qaSelectiveReady.ExcludedCategoryUnits);

        // Switching back to All surfaces the 2 untranslated UI units
        settings.SelectedContentCategories = ContentCategory.All;
        var qaAllAgain = PreBuildQaGate.Evaluate(store);
        Assert.Equal(QaReadinessLevel.WarningsOnly, qaAllAgain.Level);
        Assert.Equal(2, qaAllAgain.UntranslatedUnits.Count);
        Assert.Equal(0, qaAllAgain.ExcludedCategoryUnits);
    }

    [Fact]
    public void ProjectSettingsPersistsV16SettingsWithoutSchemaBumpAndUpdatesFingerprint()
    {
        using var ws = new TempWorkspace();
        string gameDir = ws.PathOf("game");
        Directory.CreateDirectory(Path.Combine(gameDir, "locales", "en"));
        Directory.CreateDirectory(Path.Combine(gameDir, "locales", "fr"));
        File.WriteAllText(Path.Combine(gameDir, "locales", "en", "strings.json"), """{ "greet": "Hello there, traveler!" }""");
        File.WriteAllText(Path.Combine(gameDir, "locales", "fr", "strings.json"), """{ "greet": "Bonjour, voyageur !" }""");

        string projDir = ws.PathOf("proj.locara");
        using (var store = ProjectStore.Create(projDir, "SettingsTest", gameDir))
        {
            int schemaVersion = store.Query("PRAGMA user_version", r => r.GetInt32(0)).Single();
            Assert.Equal(6, schemaVersion);

            var settings = new ProjectSettings(store);
            Assert.Equal(ContentCategory.All, settings.SelectedContentCategories);
            Assert.Equal("", settings.TargetLanguageSlot);

            settings.SelectedContentCategories = ContentCategory.DialogueAndSubtitles | ContentCategory.LoreQuestsAndItems;
            settings.TargetLanguageSlot = "fr";
        }

        using (var reopened = new ProjectStore(projDir))
        {
            var settings = new ProjectSettings(reopened);
            Assert.Equal(ContentCategory.DialogueAndSubtitles | ContentCategory.LoreQuestsAndItems, settings.SelectedContentCategories);
            Assert.Equal("fr", settings.TargetLanguageSlot);

            var service = new ProjectService(reopened);
            service.Scan();
            var unit = reopened.Units(limit: -1).Single();
            unit.Target = "مرحباً بك أيها المسافر!";
            reopened.SavePage([(unit, true)]);

            settings.TargetLanguageSlot = "";
            var previewDefault = service.Preview(final: true);

            settings.TargetLanguageSlot = "fr";
            var previewFrench = service.Preview(final: true);

            Assert.NotEqual(previewDefault.Fingerprint, previewFrench.Fingerprint);
            Assert.Contains("locales/en/strings.json", previewDefault.ChangedFiles);
            Assert.Contains("locales/fr/strings.json", previewFrench.ChangedFiles);
            Assert.DoesNotContain("locales/en/strings.json", previewFrench.ChangedFiles);
        }
    }

    [Fact]
    public void TargetLanguageSlotSkipsUnroutableSharedFilesWithoutOverwritingOriginals()
    {
        using var ws = new TempWorkspace();
        string gameDir = ws.PathOf("game");
        string enDialoguePath = Path.Combine(gameDir, "locales", "en", "dialogue.json");
        string deDialoguePath = Path.Combine(gameDir, "locales", "de", "dialogue.json");
        string sharedDataPath = Path.Combine(gameDir, "data", "shared.json");

        Directory.CreateDirectory(Path.GetDirectoryName(enDialoguePath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(deDialoguePath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(sharedDataPath)!);

        File.WriteAllText(enDialoguePath, """{ "hero_line": "Hold the line!" }""", new UTF8Encoding(false));
        File.WriteAllText(deDialoguePath, """{ "hero_line": "Haltet die Stellung!" }""", new UTF8Encoding(false));
        File.WriteAllText(sharedDataPath, """{ "shared_title": "Chronicles of Dawn" }""", new UTF8Encoding(false));

        byte[] origEnBytes = File.ReadAllBytes(enDialoguePath);
        byte[] origSharedBytes = File.ReadAllBytes(sharedDataPath);

        using var store = ProjectStore.Create(ws.PathOf("proj.locara"), "SkipUnroutable", gameDir);
        var service = new ProjectService(store);
        service.Scan();

        // Include shared.json explicitly if it was treated as auxiliary or already scanned
        var allUnits = store.Units(limit: -1);
        Assert.Equal(2, allUnits.Count);
        foreach (var unit in allUnits)
            unit.Target = unit.Path.Contains("shared.json", StringComparison.OrdinalIgnoreCase)
                ? "سجلات الفجر"
                : "اثبتوا في مواقعكم!";
        store.SavePage(allUnits.Select(u => (u, Approve: true)).ToList());

        new ProjectSettings(store).TargetLanguageSlot = "de";

        var plan = service.Preview(final: true);
        Assert.Single(plan.ChangedFiles);
        Assert.Contains("locales/de/dialogue.json", plan.ChangedFiles);
        Assert.DoesNotContain("data/shared.json", plan.ChangedFiles);
        Assert.DoesNotContain("locales/en/dialogue.json", plan.ChangedFiles);
        Assert.Equal(["data/shared.json"], plan.SkippedUnroutableFiles);
        Assert.Equal(1, plan.Resources.Sum(r => r.Translations));
        Assert.Contains("استثناء", plan.Notice, StringComparison.Ordinal);

        var build = service.Build(ws.PathOf("build-out"), final: true, reviewed: plan);
        Assert.Equal(1, build.Translations);

        var install = PackageInstaller.InstallInPlace(store, build.Directory);
        Assert.Equal(1, install.Files);
        Assert.Equal(origEnBytes, File.ReadAllBytes(enDialoguePath));
        Assert.Equal(origSharedBytes, File.ReadAllBytes(sharedDataPath));
        Assert.Contains("اثبتوا في مواقعكم!", File.ReadAllText(deDialoguePath, Encoding.UTF8), StringComparison.Ordinal);

        // Also verify when ONLY the unroutable shared file has translations: shared.json is still skipped and never overwritten
        var dialogueUnit = allUnits.Single(u => u.Path.Contains("dialogue.json", StringComparison.OrdinalIgnoreCase));
        dialogueUnit.Target = "";
        store.SavePage([(dialogueUnit, Approve: false)]);

        var sharedOnlyPlan = service.Preview(final: true);
        Assert.Empty(sharedOnlyPlan.ChangedFiles);
        Assert.DoesNotContain("تم حقن التعريب", sharedOnlyPlan.Notice, StringComparison.Ordinal);
        Assert.Equal(["data/shared.json"], sharedOnlyPlan.SkippedUnroutableFiles);
        Assert.Equal(0, sharedOnlyPlan.Resources.Sum(r => r.Translations));
        Assert.Contains("استثناء", sharedOnlyPlan.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void GettextPotExportArWithTargetLanguageSlotDeliversArPoWithoutFalseSkipOrDoubleWrite()
    {
        const string potContent = """
            msgid ""
            msgstr ""
            "Content-Type: text/plain; charset=UTF-8\n"

            msgid "Start a new journey"
            msgstr ""
            """;
        const string dePoContent = """
            msgid ""
            msgstr ""
            "Language: de\n"
            "Content-Type: text/plain; charset=UTF-8\n"

            msgid "Start a new journey"
            msgstr "Eine neue Reise beginnen"
            """;

        foreach (bool withSiblingDePo in new[] { false, true })
        {
            using var ws = new TempWorkspace();
            string gameDir = ws.PathOf("game");
            string stringsDir = Path.Combine(gameDir, "locales");
            Directory.CreateDirectory(stringsDir);

            string potPath = Path.Combine(stringsDir, "strings_template.pot");
            File.WriteAllText(potPath, potContent, new UTF8Encoding(false));
            string dePoPath = Path.Combine(stringsDir, "strings_de.po");
            if (withSiblingDePo)
                File.WriteAllText(dePoPath, dePoContent, new UTF8Encoding(false));

            using var store = ProjectStore.Create(ws.PathOf("proj.locara"), "PotExportArSlot", gameDir);
            var service = new ProjectService(store);
            service.Scan();

            var unit = Assert.Single(store.Units(limit: -1));
            unit.Target = "ابدأ رحلة جديدة";
            store.SavePage([(unit, Approve: true)]);

            var settings = new ProjectSettings(store);
            settings.TargetLanguageSlot = "de";
            settings.GettextPoTarget = "export-ar";

            var plan = service.Preview(final: true);
            Assert.Equal(["locales/strings_template_ar.po"], plan.ChangedFiles);
            Assert.Empty(plan.SkippedUnroutableFiles);
            Assert.Equal(1, plan.Resources.Sum(r => r.Translations));
            Assert.DoesNotContain("استثناء", plan.Notice, StringComparison.Ordinal);

            var build = service.Build(ws.PathOf("build-out"), final: true, reviewed: plan);
            Assert.Equal(1, build.Translations);
            string exportedAr = File.ReadAllText(Path.Combine(build.Directory, "resources", "locales", "strings_template_ar.po"), Encoding.UTF8);
            Assert.Contains("Language: ar", exportedAr, StringComparison.Ordinal);
            Assert.Contains("ابدأ رحلة جديدة", exportedAr, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TargetLanguageSlotZipArchiveBuildSucceedsRegardlessOfEntryOrder()
    {
        using var ws = new TempWorkspace();
        byte[] enBytes = Encoding.UTF8.GetBytes("""{ "greet": "Hello there, traveler!" }""");
        byte[] frBytes = Encoding.UTF8.GetBytes("""{ "greet": "Bonjour, voyageur !" }""");

        static string CreateTestZip(string zipPath, params (string EntryName, byte[] Data)[] entries)
        {
            using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            foreach (var (entryName, data) in entries)
            {
                var entry = archive.CreateEntry(entryName);
                using var stream = entry.Open();
                stream.Write(data, 0, data.Length);
            }
            return zipPath;
        }

        string zipEnFirst = CreateTestZip(ws.PathOf("en-first.zip"), ("en/strings.json", enBytes), ("fr/strings.json", frBytes));
        string zipFrFirst = CreateTestZip(ws.PathOf("fr-first.zip"), ("fr/strings.json", frBytes), ("en/strings.json", enBytes));

        foreach (var (label, zipPath) in new[] { ("enFirst", zipEnFirst), ("frFirst", zipFrFirst) })
        {
            using var store = ProjectStore.Create(ws.PathOf("proj-" + label), "ZipOrder-" + label, zipPath);
            var service = new ProjectService(store);
            service.Scan();

            var unit = Assert.Single(store.Units(limit: -1));
            unit.Target = "مرحباً بك أيها المسافر!";
            store.SavePage([(unit, Approve: true)]);

            new ProjectSettings(store).TargetLanguageSlot = "fr";
            var plan = service.Preview(final: true);
            string outDir = ws.PathOf("out-" + label);
            var build = service.Build(outDir, final: true, reviewed: plan);
            Assert.Equal(1, build.Translations);

            string builtZip = Path.Combine(outDir, Path.GetFileName(zipPath));
            Assert.True(File.Exists(builtZip));
            using var readZip = ZipFile.OpenRead(builtZip);

            using var enStream = readZip.GetEntry("en/strings.json")!.Open();
            using var enMs = new MemoryStream();
            enStream.CopyTo(enMs);
            Assert.Equal(enBytes, enMs.ToArray());

            using var frReader = new StreamReader(readZip.GetEntry("fr/strings.json")!.Open(), Encoding.UTF8);
            string frText = frReader.ReadToEnd();
            Assert.Contains("مرحباً بك أيها المسافر!", frText, StringComparison.Ordinal);
            Assert.DoesNotContain("Bonjour", frText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FilteredUnitsHonorsCategoryAndUnitIdFiltersForEditorScope()
    {
        using var ws = new TempWorkspace();
        string gameDir = ws.PathOf("game");
        Directory.CreateDirectory(Path.Combine(gameDir, "locales", "en"));
        File.WriteAllText(Path.Combine(gameDir, "locales", "en", "dialogue.json"), """
            {
              "dlg_1": "Are you ready for the journey ahead?",
              "dlg_2": "Wait by the northern gate until dawn."
            }
            """, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(gameDir, "locales", "en", "menu.json"), """
            {
              "menu_play_label": "Play Game",
              "menu_exit_label": "Exit Game"
            }
            """, new UTF8Encoding(false));

        using var store = ProjectStore.Create(ws.PathOf("proj.locara"), "EditorScope", gameDir);
        new ProjectService(store).Scan();
        string engine = new ProjectSettings(store).ScannedEngine;

        var allUnits = store.Units(limit: -1);
        Assert.Equal(4, allUnits.Count);

        // 1. Category filter isolates DialogueAndSubtitles from UiAndSettings and matches TranslationTeam.Capture
        var dialogueFiltered = store.FilteredUnits(
            search: "",
            statusFilter: "pending",
            filterUnitIds: null,
            categoryFilter: ContentCategory.DialogueAndSubtitles,
            engine: engine);
        Assert.Equal(2, dialogueFiltered.Count);
        Assert.All(dialogueFiltered, u => Assert.Contains("dialogue.json", u.Path, StringComparison.OrdinalIgnoreCase));

        var team = new TranslationTeam(store);
        var plan = team.Capture(dialogueFiltered, TestHelpers.ScopedOptions, new TeamSettings(Workers: 1));
        var capturedIds = plan.Batches.SelectMany(b => b.Rows).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(dialogueFiltered.Select(u => u.Id).ToHashSet(StringComparer.Ordinal), capturedIds);

        // Simulate Shared TM filling one dialogue unit; re-querying must still exclude UI units
        var firstDlg = dialogueFiltered[0];
        firstDlg.Target = "هل أنت مستعد للرحلة القادمة؟";
        store.SavePage([(firstDlg, Approve: false)]);

        var remainingDialogue = store.FilteredUnits(
            search: "",
            statusFilter: "pending",
            filterUnitIds: null,
            categoryFilter: ContentCategory.DialogueAndSubtitles,
            engine: engine);
        Assert.Single(remainingDialogue);
        Assert.Equal(dialogueFiltered[1].Id, remainingDialogue[0].Id);

        // 2. Unit-ID-set filters ("glossary" and "length") work with search + category filter
        var uiUnit = allUnits.Single(u => u.Source == "Play Game");
        var idSet = new HashSet<string>(StringComparer.Ordinal) { dialogueFiltered[1].Id, uiUnit.Id };

        var glossaryAllCats = store.FilteredUnits(
            search: "",
            statusFilter: "glossary",
            filterUnitIds: idSet,
            categoryFilter: ContentCategory.All,
            engine: engine);
        Assert.Equal(2, glossaryAllCats.Count);

        var lengthUiOnly = store.FilteredUnits(
            search: "Play",
            statusFilter: "length",
            filterUnitIds: idSet,
            categoryFilter: ContentCategory.UiAndSettings,
            engine: engine);
        Assert.Single(lengthUiOnly);
        Assert.Equal(uiUnit.Id, lengthUiOnly[0].Id);

        // 3. Empty/null ID set returns empty for unit-ID-set filters
        Assert.Empty(store.FilteredUnits(statusFilter: "glossary", filterUnitIds: null, categoryFilter: ContentCategory.All, engine: engine));
        Assert.Empty(store.FilteredUnits(statusFilter: "length", filterUnitIds: new HashSet<string>(), categoryFilter: ContentCategory.All, engine: engine));
    }

    [Fact]
    public void FilteredUnitsPageReturnsExactTotalCountAndSlicesAccurately()
    {
        using var ws = new TempWorkspace();
        string gameDir = ws.PathOf("game");
        Directory.CreateDirectory(Path.Combine(gameDir, "locales", "en"));
        File.WriteAllText(Path.Combine(gameDir, "locales", "en", "dialogue.json"), """
            {
              "dlg_1": "Are you ready for the northern journey?",
              "dlg_2": "Wait by the northern gate until dawn.",
              "dlg_3": "The northern wind grows colder tonight.",
              "dlg_4": "Keep your lantern lit in the fog.",
              "dlg_5": "We will meet again at sunrise."
            }
            """, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(gameDir, "locales", "en", "menu.json"), """
            {
              "menu_play_label": "Play Game",
              "menu_volume_label": "Master Volume",
              "menu_exit_label": "Exit Game"
            }
            """, new UTF8Encoding(false));

        using var store = ProjectStore.Create(ws.PathOf("proj.locara"), "PagedEditor", gameDir);
        new ProjectService(store).Scan();
        string engine = new ProjectSettings(store).ScannedEngine;

        var allUnits = store.Units(limit: -1);
        Assert.Equal(8, allUnits.Count);

        // Approve 2 units (1 dialogue, 1 UI) so status filters exercise mixed states
        var approvedDlg = allUnits.Single(u => u.Source.Contains("northern journey", StringComparison.Ordinal));
        var approvedUi = allUnits.Single(u => u.Source == "Play Game");
        approvedDlg.Target = "هل أنت مستعد للرحلة الشمالية؟";
        approvedUi.Target = "العب اللعبة";
        store.SavePage([(approvedDlg, Approve: true), (approvedUi, Approve: true)]);

        // (a) ContentCategory.All + pagination (offset/limit) + search + status
        var p1 = store.FilteredUnitsPage(categoryFilter: ContentCategory.All, engine: engine, offset: 0, limit: 3);
        var p2 = store.FilteredUnitsPage(categoryFilter: ContentCategory.All, engine: engine, offset: 3, limit: 3);
        var p3 = store.FilteredUnitsPage(categoryFilter: ContentCategory.All, engine: engine, offset: 6, limit: 3);
        var pBeyond = store.FilteredUnitsPage(categoryFilter: ContentCategory.All, engine: engine, offset: 10, limit: 3);

        Assert.Equal(8, p1.TotalCount);
        Assert.Equal(3, p1.Rows.Count);
        Assert.Equal(8, p2.TotalCount);
        Assert.Equal(3, p2.Rows.Count);
        Assert.Equal(8, p3.TotalCount);
        Assert.Equal(2, p3.Rows.Count);
        Assert.Equal(8, pBeyond.TotalCount);
        Assert.Empty(pBeyond.Rows);

        var pagedAllIds = p1.Rows.Concat(p2.Rows).Concat(p3.Rows).Select(u => u.Id).ToList();
        Assert.Equal(allUnits.Select(u => u.Id).ToList(), pagedAllIds);

        var pendingPage = store.FilteredUnitsPage(statusFilter: "pending", categoryFilter: ContentCategory.All, engine: engine, offset: 0, limit: 4);
        Assert.Equal(6, pendingPage.TotalCount);
        Assert.Equal(4, pendingPage.Rows.Count);
        Assert.All(pendingPage.Rows, u => Assert.Equal("pending", u.Status));

        // FTS search (>=3 runes) + status + pagination
        var searchP1 = store.FilteredUnitsPage(search: "northern", statusFilter: "pending", categoryFilter: ContentCategory.All, engine: engine, offset: 0, limit: 1);
        var searchP2 = store.FilteredUnitsPage(search: "northern", statusFilter: "pending", categoryFilter: ContentCategory.All, engine: engine, offset: 1, limit: 1);
        Assert.Equal(2, searchP1.TotalCount);
        Assert.Single(searchP1.Rows);
        Assert.Equal(2, searchP2.TotalCount);
        Assert.Single(searchP2.Rows);
        Assert.NotEqual(searchP1.Rows[0].Id, searchP2.Rows[0].Id);

        // Short LIKE search (<3 runes)
        var expectedShort = store.FilteredUnits(search: "at", statusFilter: "pending", categoryFilter: ContentCategory.All, engine: engine);
        var shortPage = store.FilteredUnitsPage(search: "at", statusFilter: "pending", categoryFilter: ContentCategory.All, engine: engine, offset: 0, limit: 1);
        Assert.Equal(expectedShort.Count, shortPage.TotalCount);
        Assert.Equal(expectedShort.Count > 0 ? 1 : 0, shortPage.Rows.Count);

        var noMatch = store.FilteredUnitsPage(search: "zzzz_nomatch", categoryFilter: ContentCategory.All, engine: engine, offset: 0, limit: 10);
        Assert.Equal(0, noMatch.TotalCount);
        Assert.Empty(noMatch.Rows);

        // (b) ContentCategory.DialogueAndSubtitles + pagination
        var dlgP1 = store.FilteredUnitsPage(categoryFilter: ContentCategory.DialogueAndSubtitles, engine: engine, offset: 0, limit: 2);
        var dlgP2 = store.FilteredUnitsPage(categoryFilter: ContentCategory.DialogueAndSubtitles, engine: engine, offset: 2, limit: 2);
        var dlgP3 = store.FilteredUnitsPage(categoryFilter: ContentCategory.DialogueAndSubtitles, engine: engine, offset: 4, limit: 2);
        Assert.Equal(5, dlgP1.TotalCount);
        Assert.Equal(2, dlgP1.Rows.Count);
        Assert.Equal(5, dlgP2.TotalCount);
        Assert.Equal(2, dlgP2.Rows.Count);
        Assert.Equal(5, dlgP3.TotalCount);
        Assert.Single(dlgP3.Rows);

        var allDialoguePaged = dlgP1.Rows.Concat(dlgP2.Rows).Concat(dlgP3.Rows).ToList();
        Assert.Equal(5, allDialoguePaged.Select(u => u.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(allDialoguePaged, u => Assert.Contains("dialogue.json", u.Path, StringComparison.OrdinalIgnoreCase));

        var dlgPending = store.FilteredUnitsPage(statusFilter: "pending", categoryFilter: ContentCategory.DialogueAndSubtitles, engine: engine, offset: 0, limit: 3);
        Assert.Equal(4, dlgPending.TotalCount);
        Assert.Equal(3, dlgPending.Rows.Count);

        // (c) "glossary" / "length" ID-set filters + category + pagination
        var exitUi = allUnits.Single(u => u.Source == "Exit Game");
        var pendingDialogueIds = allDialoguePaged.Where(u => u.Id != approvedDlg.Id).Take(3).Select(u => u.Id).ToList();
        var idSet = new HashSet<string>(pendingDialogueIds, StringComparer.Ordinal) { approvedUi.Id, exitUi.Id };

        var glossP1 = store.FilteredUnitsPage(statusFilter: "glossary", filterUnitIds: idSet, categoryFilter: ContentCategory.All, engine: engine, offset: 0, limit: 2);
        var glossP3 = store.FilteredUnitsPage(statusFilter: "glossary", filterUnitIds: idSet, categoryFilter: ContentCategory.All, engine: engine, offset: 4, limit: 2);
        Assert.Equal(5, glossP1.TotalCount);
        Assert.Equal(2, glossP1.Rows.Count);
        Assert.Equal(5, glossP3.TotalCount);
        Assert.Single(glossP3.Rows);

        var lenDlgP1 = store.FilteredUnitsPage(statusFilter: "length", filterUnitIds: idSet, categoryFilter: ContentCategory.DialogueAndSubtitles, engine: engine, offset: 0, limit: 2);
        var lenDlgP2 = store.FilteredUnitsPage(statusFilter: "length", filterUnitIds: idSet, categoryFilter: ContentCategory.DialogueAndSubtitles, engine: engine, offset: 2, limit: 2);
        Assert.Equal(3, lenDlgP1.TotalCount);
        Assert.Equal(2, lenDlgP1.Rows.Count);
        Assert.Equal(3, lenDlgP2.TotalCount);
        Assert.Single(lenDlgP2.Rows);
        Assert.Equal(3, lenDlgP1.Rows.Concat(lenDlgP2.Rows).Select(u => u.Id).Distinct(StringComparer.Ordinal).Count());

        var lenUiSearch = store.FilteredUnitsPage(search: "Game", statusFilter: "length", filterUnitIds: idSet, categoryFilter: ContentCategory.UiAndSettings, engine: engine, offset: 0, limit: 1);
        Assert.Equal(2, lenUiSearch.TotalCount);
        Assert.Single(lenUiSearch.Rows);
        Assert.Contains("menu.json", lenUiSearch.Rows[0].Path, StringComparison.OrdinalIgnoreCase);

        var emptyGloss = store.FilteredUnitsPage(statusFilter: "glossary", filterUnitIds: null, categoryFilter: ContentCategory.All, engine: engine, offset: 0, limit: 10);
        var emptyLen = store.FilteredUnitsPage(statusFilter: "length", filterUnitIds: new HashSet<string>(), categoryFilter: ContentCategory.DialogueAndSubtitles, engine: engine, offset: 0, limit: 10);
        Assert.Equal(0, emptyGloss.TotalCount);
        Assert.Empty(emptyGloss.Rows);
        Assert.Equal(0, emptyLen.TotalCount);
        Assert.Empty(emptyLen.Rows);
    }
}
